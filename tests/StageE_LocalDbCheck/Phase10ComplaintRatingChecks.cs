using System.Text.Json;

// Phase 10: complaint review/editing/status transitions with role restrictions, and company star ratings.
internal sealed partial class CrmChecks
{
    private async Task CheckComplaintsAndRatingsAsync(int company, int other, Session super, Session admin, Session manager, Session staff)
    {
        var p = $"tenant/{company}/";
        var otherAdminAccount = NewAccount();
        await Call("Super Admin creates another administrator for the second company", Post, $"platform/companies/{other}/admins", 200, super,
            new { otherAdminAccount.Email, displayName = "Second Company Reviewer", otherAdminAccount.Password });
        var otherAdmin = await SignInAsync("Second company administrator signs in", otherAdminAccount);

        // ---------- Ratings ----------
        JsonElement Overview(JsonElement o) => o;
        var before = Overview(await Call("Overview before any rating", Get, p + "reports/overview", 200, admin));
        Require("No ratings yet: count 0 and no average", before.GetProperty("ratingCount").GetInt32() == 0 &&
            before.GetProperty("ratingAverage").ValueKind == JsonValueKind.Null);
        object Feedback(int? rating, string type = "Feedback") => new
        {
            customerName = "Rating Customer", emailAddress = "rating@example.invalid", subject = "Store visit",
            message = "Helpful staff", type, rating
        };
        await Call("Unrated feedback is accepted (older behaviour)", Post, p + "inquiries", 200, staff, Feedback(null));
        await Call("Rating 0 rejected", Post, p + "inquiries", 400, staff, Feedback(0));
        await Call("Rating 6 rejected", Post, p + "inquiries", 400, staff, Feedback(6));
        await Call("Rating on a product inquiry rejected", Post, p + "inquiries", 400, staff, Feedback(4, "Inquiry"));
        foreach (var stars in new[] { 5, 4, 2 })
            await Call($"Staff records feedback rated {stars} stars", Post, p + "inquiries", 200, staff, Feedback(stars));
        var inquiries = await Call("Feedback list returns ratings", Get, p + "inquiries?type=Feedback", 200, staff);
        Require("Stored ratings match what customers gave (unrated stays empty)", inquiries.EnumerateArray()
            .Select(i => i.GetProperty("rating").ValueKind == JsonValueKind.Null ? 0 : i.GetProperty("rating").GetInt32())
            .OrderBy(r => r).SequenceEqual(new[] { 0, 2, 4, 5 }));
        var after = await Call("Admin dashboard overview after ratings", Get, p + "reports/overview", 200, admin);
        Require("Company average uses only given ratings: (5+4+2)/3 = 3.67 from 3 ratings",
            after.GetProperty("ratingCount").GetInt32() == 3 && after.GetProperty("ratingAverage").GetDecimal() == 3.67m);
        var managerView = await Call("Manager sees the same company rating", Get, p + "reports/overview", 200, manager);
        Require("Manager rating matches Admin rating", managerView.GetProperty("ratingAverage").GetDecimal() == 3.67m);
        var otherView = await Call("Second company overview", Get, $"tenant/{other}/reports/overview", 200, otherAdmin);
        Require("Ratings are scoped per company (second company has none)",
            otherView.GetProperty("ratingCount").GetInt32() == 0 && otherView.GetProperty("ratingAverage").ValueKind == JsonValueKind.Null);
        await Call("Second company cannot read this company's rating", Get, p + "reports/overview", 403, otherAdmin);

        // ---------- Complaint review ----------
        var complaintId = (await Call("Staff files a complaint", Post, p + "complaints", 200, staff, new
        {
            customerName = "Complaint Customer", emailAddress = "complaint@example.invalid",
            subject = "Laptop arrived with a scratched lid", message = "The lid has a 3 cm scratch. Customer wants a replacement."
        })).GetProperty("complaintId").GetInt32();
        var review = await Call("Staff opens the complaint for review", Get, p + $"complaints/{complaintId}", 200, staff);
        Require("Review returns the full message, customer, subject, date and status",
            review.GetProperty("message").GetString()!.Contains("3 cm scratch") && review.GetProperty("customerName").GetString() == "Complaint Customer" &&
            review.GetProperty("subject").GetString()!.StartsWith("Laptop") && review.GetProperty("status").GetString() == "Open" &&
            review.TryGetProperty("createdAt", out _));
        await Call("Unknown complaint returns 404", Get, p + "complaints/999999", 404, staff);
        await Call("Super Admin cannot review tenant complaints", Get, p + $"complaints/{complaintId}", 403, super);
        await Call("Another company cannot review this complaint", Get, p + $"complaints/{complaintId}", 403, otherAdmin);
        await Call("The complaint ID does not exist in the other company's data", Get, $"tenant/{other}/complaints/{complaintId}", 404, otherAdmin);

        // Status transitions (existing endpoint, any tenant role).
        var statusPath = p + $"complaints/{complaintId}/status";
        await Call("Unknown status rejected", Put, statusPath, 400, staff, new { status = "Closed" });
        var progressed = await Call("Staff moves the complaint to In Progress", Put, statusPath, 200, staff, new { status = "In Progress" });
        Require("Status change records who and when", progressed.GetProperty("status").GetString() == "In Progress" &&
            progressed.GetProperty("updatedByName").GetString() == "Test Staff" && progressed.GetProperty("updatedAt").ValueKind != JsonValueKind.Null);
        await Call("Manager resolves the complaint", Put, statusPath, 200, manager, new { status = "Resolved" });
        await Call("Admin reopens a resolved complaint", Put, statusPath, 200, admin, new { status = "Open" });
        await Call("Staff moves it back to In Progress", Put, statusPath, 200, staff, new { status = "In Progress" });
        await Call("Other company cannot change the status", Put, statusPath, 403, otherAdmin, new { status = "Resolved" });
        await Call("Super Admin cannot change the status", Put, statusPath, 403, super, new { status = "Resolved" });
        await Call("Status change on unknown complaint returns 404", Put, p + "complaints/999999/status", 404, staff, new { status = "Resolved" });

        // Detail edits (Manager/Admin only, validated, stale edits refused).
        var editPath = p + $"complaints/{complaintId}";
        var current = await Call("Manager re-reads the complaint", Get, editPath, 200, manager);
        var stamp = current.GetProperty("updatedAt").GetString();
        object Edit(string customer, string email, string subject, string message, string? expected) =>
            new { customerName = customer, emailAddress = email, subject, message, expectedUpdatedAt = expected };
        await Call("Staff cannot edit complaint details", Put, editPath, 403, staff,
            Edit("Changed", "", "Changed", "Changed", stamp));
        await Call("Edit without a subject rejected", Put, editPath, 400, manager, Edit("Complaint Customer", "", " ", "x", stamp));
        await Call("Edit with an invalid email rejected", Put, editPath, 400, manager, Edit("Complaint Customer", "not-an-email", "Subject", "x", stamp));
        await Call("Edit with an over-long message rejected", Put, editPath, 400, manager, Edit("Complaint Customer", "", "Subject", new string('x', 4001), stamp));
        var edited = await Call("Manager corrects the complaint details", Put, editPath, 200, manager,
            Edit("Complaint Customer", "complaint@example.invalid", "Laptop lid scratched on delivery", "Corrected: 3 cm scratch on the lid; replacement approved.", stamp));
        Require("Edit is saved with the editor's name and status is unchanged", edited.GetProperty("subject").GetString() == "Laptop lid scratched on delivery" &&
            edited.GetProperty("status").GetString() == "In Progress" && edited.GetProperty("updatedByName").GetString() == "Test Manager");
        await Call("A second edit based on the old version is refused as stale", Put, editPath, 409, admin,
            Edit("Complaint Customer", "", "Overwrite attempt", "Stale", stamp));
        await Call("Other company cannot edit this complaint", Put, editPath, 403, otherAdmin, Edit("x", "", "x", "x", null));
        await Call("Admin can edit with the current version", Put, editPath, 200, admin,
            Edit("Complaint Customer", "complaint@example.invalid", "Laptop lid scratched on delivery", "Replacement shipped.", edited.GetProperty("updatedAt").GetString()));
        var list = await Call("Complaint list reflects the edit", Get, p + "complaints", 200, staff);
        var row = list.EnumerateArray().Single(c => c.GetProperty("complaintId").GetInt32() == complaintId);
        Require("Listed complaint shows the saved message and status", row.GetProperty("message").GetString() == "Replacement shipped." &&
            row.GetProperty("status").GetString() == "In Progress");
    }
}
