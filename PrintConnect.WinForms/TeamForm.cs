using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using static PrintConnect.WinForms.Phase8Ui;

namespace PrintConnect.WinForms;

// Phase 9: "Manage Staff Accounts and Permissions" for one company.
//   Manager: add, rename, deactivate and reactivate Staff.  Admin: the same for Staff and Managers, plus Staff <-> Manager.
//   Administrator accounts are managed by the platform Super Admin. The API enforces every boundary.
// Customer access (permissions to records) is granted per customer on the Customers page and through lead/follow-up assignment.
internal sealed class TeamForm : CrmPage
{
    private readonly DataGridView grid;
    private readonly Label state;
    private readonly Button addButton, renameButton, roleButton, statusButton;
    private JsonElement[] members = [];

    public TeamForm() : base("Team", IsAdmin
        ? "Staff and Manager accounts for your company. Customer access is granted on the Customers page and by assigning leads."
        : "Staff accounts for your company. Customer access is granted on the Customers page and by assigning leads.")
    {
        addButton = AddButton("+  Add Team Member", true, IsManagerOrAdmin, AddAsync);
        renameButton = AddButton("Rename", false, IsManagerOrAdmin, RenameAsync);
        roleButton = AddButton("Change Role", false, IsAdmin, ChangeRoleAsync);
        statusButton = AddButton("Deactivate", false, IsManagerOrAdmin, ToggleActiveAsync);
        AddButton("↻  Refresh", false, true, LoadAsync);
        var card = GridCard(this, "Team members");
        (grid, state) = (card.Grid, card.State);
        StatusPills(grid, "Status", s => s == "Active" ? CrmTheme.Success : CrmTheme.Danger);
        grid.SelectionChanged += (_, _) => SyncButtons();
        grid.CurrentCellChanged += (_, _) => SyncButtons();
        content.Controls.Add(card.Card);
        SyncButtons();   // nothing selected yet: member actions start disabled
    }

    private JsonElement? Selected() => Find(members, "userId", SelectedKey(grid, "UserId"));

    private void SyncButtons()
    {
        var m = Selected();
        var manageable = m is JsonElement x && Bool(x, "canManage");
        renameButton.Enabled = roleButton.Enabled = statusButton.Enabled = false;
        if (!manageable) return;
        renameButton.Enabled = statusButton.Enabled = IsManagerOrAdmin;
        roleButton.Enabled = IsAdmin;
        statusButton.Text = Bool(m!.Value, "isActive") ? "Deactivate" : "Reactivate";
    }

    protected override async Task LoadAsync()
    {
        SetState(state, "Loading team…");
        members = await GetArrayAsync(Prefix + "team");
        // The hidden key column is last, so the grid's default current cell (column 0) is always a visible one.
        var table = Table("Name", "Email", "Role", "Status", "Member since", "Deactivated", "You can manage", "UserId");
        foreach (var m in members)
            table.Rows.Add(Str(m, "displayName") + (Bool(m, "isSelf") ? "  (you)" : ""), Str(m, "email"), Str(m, "role"),
                Bool(m, "isActive") ? "Active" : "Inactive", LocalTime(m, "createdAt", "MMM d, yyyy"), LocalTime(m, "deactivatedAt", "MMM d, yyyy"),
                Bool(m, "canManage") ? "Yes" : "—", Str(m, "userId"));
        Bind(grid, table, SelectedKey(grid, "UserId"), "UserId", hideId: true);
        SetState(state, members.Length == 0 ? "No team members." : null);
        SyncButtons();
        Info($"{members.Count(m => Bool(m, "isActive"))} active member(s). Your role: {ApiClient.TenantRole}.");
    }

    private async Task AddAsync()
    {
        var roles = IsAdmin ? new[] { "Staff", "Manager" } : new[] { "Staff" };
        var name = new TextBox { MaxLength = 150 };
        var email = new TextBox { MaxLength = 256 };
        var role = Combo(roles, "Staff");
        var password = new TextBox { MaxLength = 256, UseSystemPasswordChar = true };
        var confirm = new TextBox { MaxLength = 256, UseSystemPasswordChar = true };
        var note = new Label { AutoSize = true, ForeColor = CrmTheme.Muted, Text = "Give the temporary password to the member in person. Passwords need upper and lower case, a digit and a symbol." };
        string? Validate() =>
            name.Text.Trim().Length == 0 || email.Text.Trim().Length == 0 || password.Text.Length == 0 ? "Complete the required fields." :
            password.Text != confirm.Text ? "Passwords must match." : null;
        if (!ShowEditor(this, "Add Team Member", Validate, ("Display name", name), ("Email", email), ("Role", role),
                ("Temporary password", password), ("Confirm password", confirm), ("Note", note))) return;
        var body = new { email = email.Text.Trim(), displayName = name.Text.Trim(), password = password.Text, role = role.SelectedItem?.ToString() };
        password.Clear(); confirm.Clear();
        if (Report(await SendAsync(HttpMethod.Post, Prefix + "team", body))) await LoadAsync();
    }

    private async Task RenameAsync()
    {
        if (Selected() is not JsonElement m) return;
        var name = new TextBox { Text = Str(m, "displayName"), MaxLength = 150 };
        if (!ShowEditor(this, "Rename Team Member", () => name.Text.Trim().Length == 0 ? "Enter a name." : null, ("Display name", name))) return;
        if (Report(await SendAsync(HttpMethod.Put, Prefix + $"team/{Uri.EscapeDataString(Str(m, "userId"))}", new { displayName = name.Text.Trim() }))) await LoadAsync();
    }

    private async Task ChangeRoleAsync()
    {
        if (Selected() is not JsonElement m) return;
        var role = Combo(new[] { "Staff", "Manager" }, Str(m, "role"));
        var note = new Label { AutoSize = true, ForeColor = CrmTheme.Muted, Text = "The member is signed out and must sign in again to use the new role." };
        if (!ShowEditor(this, $"Change role: {Str(m, "displayName")}", () => null, ("Role", role), ("Effect", note))) return;
        if (Report(await SendAsync(HttpMethod.Post, Prefix + $"team/{Uri.EscapeDataString(Str(m, "userId"))}/role", new { role = role.SelectedItem?.ToString() }))) await LoadAsync();
    }

    private async Task ToggleActiveAsync()
    {
        if (Selected() is not JsonElement m) return;
        var active = Bool(m, "isActive");
        var reason = new TextBox { MaxLength = 500 };
        var note = new Label { AutoSize = true, ForeColor = CrmTheme.Muted, Text = active
            ? "The member is signed out immediately and cannot sign in until reactivated. Their records and history are kept."
            : "The member can sign in again." };
        if (!ShowEditor(this, $"{(active ? "Deactivate" : "Reactivate")} {Str(m, "displayName")}",
                () => reason.Text.Trim().Length == 0 ? "Enter a reason for the audit log." : null, ("Effect", note), ("Reason", reason))) return;
        var path = Prefix + $"team/{Uri.EscapeDataString(Str(m, "userId"))}/{(active ? "deactivate" : "activate")}";
        if (Report(await SendAsync(HttpMethod.Post, path, new { reason = reason.Text.Trim() }))) await LoadAsync();
    }
}
