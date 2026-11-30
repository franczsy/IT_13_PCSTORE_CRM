using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.entities;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;
using Printcconnect.api;
using Printcconnect.api.Crm;
using Printcconnect.api.Provisioning;
using Printcconnect.api.Sales;
using Printcconnect.api.Security;

var builder = WebApplication.CreateBuilder(args);

// Provisioning CLI runs: keep console output to the command's own result lines.
if (ProvisioningCli.IsProvisioningCommand(args))
    builder.Logging.AddFilter("Microsoft", LogLevel.Warning);

// 1. Setup Master CRM Database (M DB)
builder.Services.AddDbContext<MasterCrmDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("MasterCrm")));

// 2. Setup Identity for Logins. Phase 8A: roles enabled (AspNetRoles tables already exist).
builder.Services.AddIdentityApiEndpoints<IdentityUser>()
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<MasterCrmDbContext>();

// Phase 8A: tenant membership + role policies, re-checked against the database on every request.
builder.Services.AddPcStoreAuthorization();
builder.Services.AddControllers();
builder.Services.AddOpenApi();

// 3. Register the Tenant Factory
builder.Services.AddScoped<ITenantCrmDbContextFactory, TenantCrmDbContextFactory>();
builder.Services.AddScoped<SalesService>();       // Phase 8B
builder.Services.AddScoped<InventoryLedger>();    // Phase 8B
builder.Services.AddScoped<TransferService>();    // Phase 8C
builder.Services.AddScoped<ReturnsService>();     // Phase 8D

var app = builder.Build();

// Phase 8A: server-side account provisioning (no HTTP endpoint). See Provisioning/ProvisioningCli.cs.
if (ProvisioningCli.IsProvisioningCommand(args))
{
    Environment.ExitCode = await ProvisioningCli.RunAsync(app.Services, args);
    return;
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

// Phase 8A: public self-registration is closed. Accounts are created only by the provisioning CLI
// (Super Admin, initial users) and, from Stage E, by authorized administrators.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/register", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});

// A suspended/unmapped tenant reaching the factory is a 403, not a 500.
// Phase 9: unreachable databases answer 503 and unexpected errors 500 with a reference, instead of
// escaping the pipeline. See ErrorHandling.cs.
app.UseApiErrorHandling();
app.ReportDatabaseStatusOnStart();

app.UseAuthentication();
app.UseAuthorization();
app.MapIdentityApi<IdentityUser>();
app.MapControllers();

// Public health-check page
app.MapGet("/", () => "PC Store CRM API is running");

// Every endpoint on "secured" requires a logged-in user
var secured = app.MapGroup("")
    .RequireAuthorization(policy => policy
        .AddAuthenticationSchemes(IdentityConstants.BearerScheme)
        .RequireAuthenticatedUser());

// Phase 5: a protected probe to validate the same bearer authentication
// used by product and inventory endpoints, before opening the dashboard.
secured.MapGet("/auth/check", async (System.Security.Claims.ClaimsPrincipal user, AccessResolver resolver) =>
{
    var access = await resolver.ResolveAsync(user);
    return access.UserFound && !access.LockedOut && !access.SessionRevoked
        ? Results.Ok(new { authenticated = true })
        : Results.StatusCode(StatusCodes.Status403Forbidden);
});

// Phase 8A: who am I, which company and role. The desktop client uses this instead of a
// hard-coded company ID. Returns Master-level facts only.
secured.MapGet("/auth/me", async (System.Security.Claims.ClaimsPrincipal user, AccessResolver resolver) =>
{
    var a = await resolver.ResolveAsync(user);
    var tenantDenied = a.CompanyId is int cid ? a.DenyTenantReason(cid) : a.DenyTenantReason(-1);
    return Results.Ok(new
    {
        email = a.Email,
        isSuperAdmin = a.IsSuperAdmin,
        tenantRole = a.TenantRole,
        companyId = a.CompanyId,
        companyName = a.CompanyName,
        displayName = a.DisplayName,
        companyActive = a.CompanyActive,
        membershipActive = a.MembershipActive,
        canAccessTenant = a.CompanyId is not null && tenantDenied is null,
        tenantAccessDeniedReason = a.CompanyId is null ? null : tenantDenied
    });
});

// ---------- MASTER DB (platform administration: Super Admin only) ----------
var platform = app.MapGroup("/platform").RequireAuthorization(Policies.PlatformSuperAdmin);

platform.MapPlatformAdministration();
platform.MapPlatformCommercial();   // Phase 9: subscriptions, terms and conditions

platform.MapPost("/devices", async (Device device, MasterCrmDbContext db,
    System.Security.Claims.ClaimsPrincipal user, HttpContext http) =>
{
    device.DeviceId = 0;
    db.Devices.Add(device);
    await db.SaveChangesAsync();
    PlatformAudit.Add(db, "Device.Created", true,
        user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, user.Identity?.Name,
        "Device", device.DeviceId.ToString(), device.CompanyId, new { device.DeviceCode, device.DeviceName },
        http.Connection.RemoteIpAddress?.ToString());
    await db.SaveChangesAsync();
    return Results.Ok(new { Message = "Device added successfully!", DeviceId = device.DeviceId });
});

// ---------- TENANT DB ----------
// Phase 8A: every tenant route requires an active membership in {companyId}.
// Elevated operations add a stricter policy on top. Super Admin has no membership => 403.
var tenant = app.MapGroup("/tenant/{companyId:int}").RequireAuthorization(Policies.TenantAnyRole);

// Phase 9: customers (with Staff assignment scope), leads, follow-ups, promotions, retention,
// business settings, staff performance, terms acceptance, and team management. See Crm/CrmEndpoints.cs.
tenant.MapGroup("").MapCrmWorkflows();
tenant.MapTeamManagement();

tenant.MapPost("/products", async (
    int companyId, Product product, ITenantCrmDbContextFactory tenantFactory) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    if (string.IsNullOrWhiteSpace(product.ProductCode) || string.IsNullOrWhiteSpace(product.ProductName) || product.UnitPrice < 0)
        return Results.BadRequest("Product code/name required and price must be non-negative.");
    if (await tenantDb.Products.AnyAsync(x => x.ProductCode == product.ProductCode))
        return Results.Conflict("Product code already exists.");
    tenantDb.Products.Add(product);
    await tenantDb.SaveChangesAsync();
    return Results.Ok(new { Message = "Product added successfully!", ProductId = product.ProductId });
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

tenant.MapGet("/products", async (
    int companyId, ITenantCrmDbContextFactory tenantFactory) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    return Results.Ok(await tenantDb.Products.ToListAsync());
});

// Inquiry / Complaint / Feedback
tenant.MapPost("/inquiries", async (
    int companyId, Inquiry inquiry, ITenantCrmDbContextFactory tenantFactory) =>
{
    // Old desktop builds still send complaints here. Redirect them to the dedicated table.
    if (string.Equals(inquiry.Type, "Complaint", StringComparison.OrdinalIgnoreCase))
    {
        await using var complaintsDb = await tenantFactory.CreateAsync(companyId);
        var complaint = new Complaint
        {
            CustomerName = inquiry.CustomerName, EmailAddress = inquiry.EmailAddress,
            Subject = inquiry.Subject, Message = inquiry.Message,
            Status = "Open", CreatedAt = DateTime.UtcNow
        };
        complaintsDb.Complaints.Add(complaint);
        await complaintsDb.SaveChangesAsync();
        return Results.Ok(new { Message = "Complaint submitted successfully!", complaint.ComplaintId });
    }
    var allowed = new[] { "Inquiry", "Feedback" };
    if (!allowed.Contains(inquiry.Type, StringComparer.OrdinalIgnoreCase))
        return Results.BadRequest("Type must be Inquiry, Complaint or Feedback.");
    // Phase 10: optional 1-5 star rating, accepted only on customer feedback.
    if (inquiry.Rating is int rating)
    {
        if (!string.Equals(inquiry.Type, "Feedback", StringComparison.OrdinalIgnoreCase))
            return Results.BadRequest(new { message = "A star rating can only be recorded with customer feedback." });
        if (rating is < 1 or > 5)
            return Results.BadRequest(new { message = "The rating must be from 1 to 5 stars." });
    }

    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    inquiry.InquiryId = 0;
    inquiry.CreatedAt = DateTime.UtcNow;
    tenantDb.Inquiries.Add(inquiry);
    await tenantDb.SaveChangesAsync();
    return Results.Ok(new { Message = $"{inquiry.Type} submitted successfully!", InquiryId = inquiry.InquiryId });
});

tenant.MapGet("/inquiries", async (
    int companyId, string? type, ITenantCrmDbContextFactory tenantFactory) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    var query = tenantDb.Inquiries.AsQueryable();
    // Complaints have their own table and endpoint now.
    query = query.Where(x => x.Type != "Complaint");
    if (!string.IsNullOrWhiteSpace(type))
        query = query.Where(x => x.Type == type);
    return Results.Ok(await query.OrderByDescending(x => x.CreatedAt).ToListAsync());
});

tenant.MapPut("/inquiries/{id:int}/status", async (
    int companyId, int id, UpdateStatusRequest request, ITenantCrmDbContextFactory tenantFactory) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    var item = await tenantDb.Inquiries.FindAsync(id);
    if (item == null) return Results.NotFound();
    item.Status = request.Status;
    await tenantDb.SaveChangesAsync();
    return Results.Ok(item);
});

// Complaints are managed separately from customer inquiries.
tenant.MapPost("/complaints", async (
    int companyId, Complaint complaint, ITenantCrmDbContextFactory factory) =>
{
    if (string.IsNullOrWhiteSpace(complaint.CustomerName) || string.IsNullOrWhiteSpace(complaint.Subject))
        return Results.BadRequest("Customer name and subject are required.");
    await using var db = await factory.CreateAsync(companyId);
    complaint.ComplaintId = 0;
    complaint.LegacyInquiryId = null;
    complaint.Status = "Open";
    complaint.CreatedAt = DateTime.UtcNow;
    db.Complaints.Add(complaint);
    await db.SaveChangesAsync();
    return Results.Ok(new { Message = "Complaint submitted successfully!", complaint.ComplaintId });
});

tenant.MapGet("/complaints", async (
    int companyId, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    return Results.Ok(await db.Complaints.AsNoTracking()
        .OrderByDescending(c => c.CreatedAt).ToListAsync());
});

// Any tenant role may move a complaint between Open, In Progress and Resolved (front-line handling).
// Editing the complaint's details is Manager/Admin only: see Crm/ComplaintEndpoints.cs.
tenant.MapPut("/complaints/{id:int}/status", async (
    int companyId, int id, UpdateStatusRequest request, ITenantCrmDbContextFactory factory,
    AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user) =>
{
    if (request.Status is not ("Open" or "In Progress" or "Resolved"))
        return Results.BadRequest(new { message = "Status must be Open, In Progress, or Resolved." });
    await using var db = await factory.CreateAsync(companyId);
    var complaint = await db.Complaints.FindAsync(id);
    if (complaint == null) return Results.NotFound(new { message = "Complaint not found. It may have been removed; refresh the list." });
    if (complaint.Status != request.Status)
    {
        var me = await resolver.ResolveAsync(user);
        complaint.Status = request.Status;
        complaint.UpdatedAt = DateTime.UtcNow;
        complaint.UpdatedByName = me.DisplayName ?? me.Email;   // Phase 10
        await db.SaveChangesAsync();
    }
    return Results.Ok(complaint);
});
tenant.MapGroup("").MapComplaintReview();   // Phase 10: GET /complaints/{id}, PUT /complaints/{id}

// Phase 9: GET/POST /customers moved to Crm/CrmEndpoints.cs (validated DTO, Staff assignment scope).

// Phase 8B: a new sale is created as a completed ("Paid") order and deducts stock atomically.
// 400 = invalid request, 409 = insufficient stock (with requested/available per product).
// Nothing is written unless every line can be fulfilled. See Sales/SalesService.cs.
// Phase 9: Staff may record sales only for customers they are authorized to see.
tenant.MapPost("/orders", async (
    int companyId, CreateOrderRequest request, ITenantCrmDbContextFactory tenantFactory,
    SalesService sales, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    if (await tenantDb.Customers.AnyAsync(c => c.CustomerId == request.CustomerId, ct) &&
        !await CustomerScope.CanSeeCustomerAsync(tenantDb, me, request.CustomerId, ct))
        return CustomerScope.NotAssigned();
    var items = (request.Items ?? []).Select(i => (i.ProductId, i.Quantity)).ToList();

    var result = await sales.CreateCompletedSaleAsync(tenantDb, request.CustomerId, request.BranchId, items,
        request.ClientRequestId, new StockActor(me.UserId, me.DisplayName ?? me.Email), ct);

    return result switch
    {
        SaleResult.Created c => Results.Ok(new
        {
            Message = "Order created successfully!", c.OrderId, c.TotalAmount, c.Status, c.BranchId, Duplicate = false,
            Items = c.Lines.Select(l => new { l.ProductId, l.Quantity, l.UnitPrice, l.RemainingStock })
        }),
        SaleResult.Duplicate d => Results.Ok(new
        {
            Message = "This order was already submitted; no additional stock was deducted.",
            d.OrderId, d.TotalAmount, d.Status, Duplicate = true
        }),
        SaleResult.InsufficientStock s => Results.Json(new
        {
            Error = "InsufficientStock", s.Message,
            Items = s.Lines.Select(l => new { l.ProductId, l.ProductCode, l.ProductName, l.Requested, l.Available, l.BranchId, l.BranchCode })
        }, statusCode: StatusCodes.Status409Conflict),
        SaleResult.Invalid v => Results.Json(new { Error = v.Code, v.Message, v.Details }, statusCode: StatusCodes.Status400BadRequest),
        _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
    };
});

// Phase 8B: projected to a DTO (the Phase 7 version returned entities and failed with a JSON reference cycle).
tenant.MapGet("/orders", async (
    int companyId, ITenantCrmDbContextFactory tenantFactory, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    var scope = await CustomerScope.AuthorizedIdsAsync(tenantDb, await resolver.ResolveAsync(user));
    var orders = await tenantDb.Orders.AsNoTracking()
        .Where(o => scope == null || scope.Contains(o.CustomerId))
        .OrderByDescending(o => o.OrderDate)
        .Select(o => new
        {
            o.OrderId, o.CustomerId, o.OrderDate, o.Status, o.TotalAmount, o.BranchId,
            Customer = o.Customer == null ? null : new { o.Customer.CustomerId, o.Customer.CustomerName },
            OrderItems = o.OrderItems.Select(oi => new
            {
                oi.OrderItemId, oi.ProductId, oi.Quantity, oi.UnitPrice,
                Product = oi.Product == null ? null : new { oi.Product.ProductCode, oi.Product.ProductName }
            })
        })
        .ToListAsync();
    return Results.Ok(orders);
});

// ---------- Phase 8D: order lifecycle, returns and rejections ----------
// Read / request / receive / inspect: any tenant role. Cancellations and every stock decision: Manager/Admin.
tenant.MapGet("/orders/lookup", async (int companyId, string? term, int? take, ITenantCrmDbContextFactory factory,
    AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var scope = await CustomerScope.AuthorizedIdsAsync(db, await resolver.ResolveAsync(user));
    var q = db.Orders.AsNoTracking().Where(o => scope == null || scope.Contains(o.CustomerId));
    var t = term?.Trim().TrimStart('#') ?? "";
    if (t.Length > 0)
        q = int.TryParse(t, out var id) ? q.Where(o => o.OrderId == id || o.Customer!.CustomerName.Contains(t))
                                        : q.Where(o => o.Customer!.CustomerName.Contains(t));
    return Results.Ok(await q.OrderByDescending(o => o.OrderId).Take(Math.Clamp(take ?? 50, 1, 200))
        .Select(o => new { o.OrderId, o.OrderDate, o.Status, o.TotalAmount, o.CustomerId, CustomerName = o.Customer!.CustomerName,
            SellingBranchCode = db.Branches.Where(b => b.BranchId == (o.BranchId ?? BranchDefaults.MainBranchId)).Select(b => b.BranchCode).FirstOrDefault() })
        .ToListAsync());
});

tenant.MapGet("/orders/{orderId:int}/returnable", async (int companyId, int orderId, ITenantCrmDbContextFactory factory, ReturnsService returns,
    AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var db = await factory.CreateAsync(companyId);
    if (await CustomerScope.DenyOrderAsync(db, await resolver.ResolveAsync(user), orderId, ct) is { } denied) return denied;
    return (await returns.GetOrderAsync(db, orderId, ct)).ToHttp();
});

tenant.MapPost("/orders/{orderId:int}/dispatch", async (int companyId, int orderId, ITenantCrmDbContextFactory factory, ReturnsService returns,
    AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    if (await CustomerScope.DenyOrderAsync(db, me, orderId, ct) is { } denied) return denied;
    return (await returns.DispatchAsync(db, orderId, new StockActor(me.UserId, me.DisplayName ?? me.Email), ct)).ToHttp();
});

tenant.MapPost("/orders/{orderId:int}/deliver", async (int companyId, int orderId, ITenantCrmDbContextFactory factory, ReturnsService returns,
    AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    if (await CustomerScope.DenyOrderAsync(db, me, orderId, ct) is { } denied) return denied;
    return (await returns.DeliverAsync(db, orderId, new StockActor(me.UserId, me.DisplayName ?? me.Email), ct)).ToHttp();
});

tenant.MapPost("/orders/{orderId:int}/cancel", async (int companyId, int orderId, ReasonRequest request, ITenantCrmDbContextFactory factory,
    ReturnsService returns, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    return (await returns.CancelOrderAsync(db, orderId, request.Reason, new StockActor(me.UserId, me.DisplayName ?? me.Email), ct)).ToHttp();
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

tenant.MapPost("/returns", async (int companyId, CreateReturnRequest request, ITenantCrmDbContextFactory factory,
    ReturnsService returns, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    if (await CustomerScope.DenyOrderAsync(db, me, request.OrderId, ct) is { } denied) return denied;
    return (await returns.CreateReturnAsync(db, request.OrderId, request.ReturnType, request.Reason, request.Items, request.ClientRequestId,
        new StockActor(me.UserId, me.DisplayName ?? me.Email), ct)).ToHttp();
});

tenant.MapGet("/returns", async (int companyId, string? status, int? orderId, int? take, ITenantCrmDbContextFactory factory,
    AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var scope = await CustomerScope.AuthorizedIdsAsync(db, await resolver.ResolveAsync(user));
    var q = db.SalesReturns.AsNoTracking().Where(r => scope == null || scope.Contains(r.Order!.CustomerId));
    if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
    if (orderId is int oid) q = q.Where(r => r.OrderId == oid);
    return Results.Ok(await q.OrderByDescending(r => r.SalesReturnId).Take(Math.Clamp(take ?? 200, 1, 1000))
        .Select(r => new
        {
            r.SalesReturnId, r.ReturnNumber, r.OrderId, r.ReturnType, r.Status, r.Reason,
            CustomerName = r.Order!.Customer!.CustomerName,
            r.SellingBranchId, SellingBranchCode = db.Branches.Where(b => b.BranchId == r.SellingBranchId).Select(b => b.BranchCode).FirstOrDefault(),
            r.ReceivingBranchId, ReceivingBranchCode = db.Branches.Where(b => b.BranchId == r.ReceivingBranchId).Select(b => b.BranchCode).FirstOrDefault(),
            r.RequestedAt, r.RequestedByName, r.ReceivedAt, r.ReceivedByName, r.CompletedAt, r.CancelledAt, r.CancelledByName,
            Items = r.Items.OrderBy(i => i.SalesReturnItemId).Select(i => new
            {
                i.SalesReturnItemId, i.OrderItemId, i.ProductId, i.Product!.ProductCode, i.Product.ProductName, i.Quantity, i.UnitPriceSnapshot, i.InspectedAt,
                Inspections = i.Inspections.OrderBy(x => x.ReturnInspectionId).Select(x => new
                { x.ReturnInspectionId, x.Quantity, x.Condition, x.Notes, x.Disposition, x.InspectedAt, x.InspectedByName, x.DecidedAt, x.DecidedByName })
            })
        }).ToListAsync());
});

tenant.MapPost("/returns/{returnId:int}/receive", async (int companyId, int returnId, ReceiveReturnRequest request, ITenantCrmDbContextFactory factory,
    ReturnsService returns, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    if (await CustomerScope.DenyReturnAsync(db, me, returnId, ct) is { } denied) return denied;
    return (await returns.ReceiveAsync(db, returnId, request.ReceivingBranchId, new StockActor(me.UserId, me.DisplayName ?? me.Email), ct)).ToHttp();
});

tenant.MapPost("/returns/{returnId:int}/inspect", async (int companyId, int returnId, InspectReturnRequest request, ITenantCrmDbContextFactory factory,
    ReturnsService returns, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    if (await CustomerScope.DenyReturnAsync(db, me, returnId, ct) is { } denied) return denied;
    return (await returns.InspectAsync(db, returnId, request.Items, new StockActor(me.UserId, me.DisplayName ?? me.Email), ct)).ToHttp();
});

tenant.MapPost("/returns/{returnId:int}/cancel", async (int companyId, int returnId, ReasonRequest request, ITenantCrmDbContextFactory factory,
    ReturnsService returns, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    return (await returns.CancelReturnAsync(db, returnId, request.Reason, new StockActor(me.UserId, me.DisplayName ?? me.Email), ct)).ToHttp();
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

tenant.MapPost("/return-inspections/{inspectionId:int}/decide", async (int companyId, int inspectionId, DecideReturnRequest request,
    ITenantCrmDbContextFactory factory, ReturnsService returns, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    return (await returns.DecideAsync(db, inspectionId, request.Action, request.Reason, request.SupplierId, request.Reference,
        new StockActor(me.UserId, me.DisplayName ?? me.Email), ct)).ToHttp();
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

// ---------- Phase 8C: branches (read: any tenant role; manage: Admin) ----------
tenant.MapGet("/branches", async (int companyId, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var stock = await db.BranchInventories.AsNoTracking().Where(b => b.Bucket == StockBuckets.Available)
        .GroupBy(b => b.BranchId)
        .Select(g => new { BranchId = g.Key, Units = g.Sum(x => x.Quantity), Products = g.Count(x => x.Quantity > 0) })
        .ToDictionaryAsync(x => x.BranchId);
    var branches = await db.Branches.AsNoTracking().OrderBy(b => b.BranchId).ToListAsync();
    return Results.Ok(branches.Select(b => new
    {
        b.BranchId, b.BranchCode, b.BranchName, b.Address, b.IsActive,
        IsMain = b.BranchId == BranchDefaults.MainBranchId,
        AvailableUnits = stock.TryGetValue(b.BranchId, out var s) ? s.Units : 0m,
        ProductsInStock = stock.TryGetValue(b.BranchId, out var s2) ? s2.Products : 0,
        b.CreatedAt, b.UpdatedAt, b.UpdatedByName
    }));
});

tenant.MapPost("/branches", async (int companyId, BranchRequest request, ITenantCrmDbContextFactory factory,
    AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user) =>
{
    var (code, name, address, error) = BranchInput.Normalize(request);
    if (error is not null) return Results.Json(new { Error = "InvalidBranch", Message = error }, statusCode: 400);
    await using var db = await factory.CreateAsync(companyId);
    if (await db.Branches.AnyAsync(b => b.BranchCode == code))
        return Results.Json(new { Error = "DuplicateBranchCode", Message = $"Branch code {code} already exists." }, statusCode: 409);
    var me = await resolver.ResolveAsync(user);
    var branch = new Branch { BranchCode = code!, BranchName = name!, Address = address, IsActive = true, CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow, UpdatedByUserId = me.UserId, UpdatedByName = me.DisplayName ?? me.Email };
    db.Branches.Add(branch);
    try { await db.SaveChangesAsync(); }
    catch (DbUpdateException ex) when (BranchStock.IsUniqueViolation(ex))
    { return Results.Json(new { Error = "DuplicateBranchCode", Message = $"Branch code {code} already exists." }, statusCode: 409); }
    return Results.Ok(new { Message = "Branch created.", branch.BranchId, branch.BranchCode });
}).RequireAuthorization(Policies.TenantAdmin);

tenant.MapPut("/branches/{branchId:int}", async (int companyId, int branchId, BranchRequest request, ITenantCrmDbContextFactory factory,
    AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user) =>
{
    var (code, name, address, error) = BranchInput.Normalize(request);
    if (error is not null) return Results.Json(new { Error = "InvalidBranch", Message = error }, statusCode: 400);
    await using var db = await factory.CreateAsync(companyId);
    var branch = await db.Branches.FirstOrDefaultAsync(b => b.BranchId == branchId);
    if (branch is null) return Results.NotFound(new { Error = "BranchNotFound", Message = $"Branch {branchId} not found." });
    if (branchId == BranchDefaults.MainBranchId && code != BranchDefaults.MainBranchCode)
        return Results.Json(new { Error = "MainBranchCode", Message = "The MAIN branch code cannot be changed." }, statusCode: 400);
    if (await db.Branches.AnyAsync(b => b.BranchCode == code && b.BranchId != branchId))
        return Results.Json(new { Error = "DuplicateBranchCode", Message = $"Branch code {code} already exists." }, statusCode: 409);
    var me = await resolver.ResolveAsync(user);
    branch.BranchCode = code!; branch.BranchName = name!; branch.Address = address;
    branch.UpdatedAt = DateTime.UtcNow; branch.UpdatedByUserId = me.UserId; branch.UpdatedByName = me.DisplayName ?? me.Email;
    try { await db.SaveChangesAsync(); }
    catch (DbUpdateException ex) when (BranchStock.IsUniqueViolation(ex))
    { return Results.Json(new { Error = "DuplicateBranchCode", Message = $"Branch code {code} already exists." }, statusCode: 409); }
    return Results.Ok(new { Message = "Branch updated.", branch.BranchId, branch.BranchCode });
}).RequireAuthorization(Policies.TenantAdmin);

// Deactivation is refused while the branch still holds stock (move it out with a transfer first),
// and MAIN can never be deactivated. The check and the update are one atomic statement.
tenant.MapPost("/branches/{branchId:int}/deactivate", async (int companyId, int branchId, ITenantCrmDbContextFactory factory,
    AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user) =>
{
    if (branchId == BranchDefaults.MainBranchId)
        return Results.Json(new { Error = "MainBranch", Message = "The MAIN branch cannot be deactivated." }, statusCode: 400);
    await using var db = await factory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    var name = me.DisplayName ?? me.Email;
    var rows = await db.Database.ExecuteSqlInterpolatedAsync($@"
UPDATE dbo.Branches SET IsActive = 0, UpdatedAt = SYSUTCDATETIME(), UpdatedByUserId = {me.UserId}, UpdatedByName = {name}
WHERE BranchId = {branchId} AND IsActive = 1
  AND NOT EXISTS (SELECT 1 FROM dbo.BranchInventories WITH (UPDLOCK, HOLDLOCK) WHERE BranchId = {branchId} AND Quantity > 0);");
    if (rows == 1) return Results.Ok(new { Message = "Branch deactivated.", BranchId = branchId });
    var branch = await db.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.BranchId == branchId);
    if (branch is null) return Results.NotFound(new { Error = "BranchNotFound", Message = $"Branch {branchId} not found." });
    if (!branch.IsActive) return Results.Ok(new { Message = "Branch was already inactive.", BranchId = branchId });
    var units = await db.BranchInventories.Where(b => b.BranchId == branchId).SumAsync(b => (decimal?)b.Quantity) ?? 0m;
    return Results.Json(new { Error = "BranchHasStock",
        Message = $"Branch {branch.BranchCode} still holds {SaleResult.Qty(units)} unit(s). Transfer the stock to another branch before deactivating." },
        statusCode: 409);
}).RequireAuthorization(Policies.TenantAdmin);

tenant.MapPost("/branches/{branchId:int}/activate", async (int companyId, int branchId, ITenantCrmDbContextFactory factory,
    AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var branch = await db.Branches.FirstOrDefaultAsync(b => b.BranchId == branchId);
    if (branch is null) return Results.NotFound(new { Error = "BranchNotFound", Message = $"Branch {branchId} not found." });
    if (!branch.IsActive)
    {
        var me = await resolver.ResolveAsync(user);
        branch.IsActive = true; branch.UpdatedAt = DateTime.UtcNow; branch.UpdatedByUserId = me.UserId; branch.UpdatedByName = me.DisplayName ?? me.Email;
        await db.SaveChangesAsync();
    }
    return Results.Ok(new { Message = "Branch active.", BranchId = branchId });
}).RequireAuthorization(Policies.TenantAdmin);

// Stock held at one branch (Available). Any tenant role: Staff need product availability for sales.
// ?availableOnly=true returns only saleable rows (active product, quantity > 0): used by the Sales screen.
tenant.MapGet("/branches/{branchId:int}/inventory", async (int companyId, int branchId, bool? availableOnly, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    if (!await db.Branches.AnyAsync(b => b.BranchId == branchId))
        return Results.NotFound(new { Error = "BranchNotFound", Message = $"Branch {branchId} not found." });
    var q = db.BranchInventories.AsNoTracking().Where(b => b.BranchId == branchId && b.Bucket == StockBuckets.Available);
    if (availableOnly == true) q = q.Where(b => b.Quantity > 0 && b.Product!.IsActive);
    return Results.Ok(await q
        .OrderBy(b => b.Product!.ProductName)
        .Select(b => new
        {
            b.ProductId, b.Product!.ProductCode, b.Product.ProductName, b.Product.IsActive, b.Product.UnitPrice,
            QuantityOnHand = b.Quantity,
            ReorderLevel = db.Inventories.Where(i => i.ProductId == b.ProductId).Select(i => (decimal?)i.ReorderLevel).FirstOrDefault() ?? 0m,
            b.UpdatedAt
        }).ToListAsync());
});

// ---------- Phase 8C: stock transfers (Manager/Admin) ----------
tenant.MapPost("/stock-transfers", async (int companyId, CreateTransferRequest request, ITenantCrmDbContextFactory factory,
    TransferService transfers, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    var items = (request.Items ?? []).Select(i => (i.ProductId, i.Quantity)).ToList();
    var result = await transfers.CreateAsync(db, request.FromBranchId, request.ToBranchId, items, request.Notes,
        request.ClientRequestId, new StockActor(me.UserId, me.DisplayName ?? me.Email), ct);
    return result switch
    {
        TransferResult.Created c => Results.Ok(new
        {
            Message = $"Transfer {c.TransferNumber} completed.", c.StockTransferId, c.TransferNumber, Duplicate = false,
            Items = c.Lines.Select(l => new { l.ProductId, l.Quantity, l.FromRemaining, l.ToNewBalance })
        }),
        TransferResult.Duplicate d => Results.Ok(new
        {
            Message = $"Transfer {d.TransferNumber} was already submitted; no additional stock was moved.",
            d.StockTransferId, d.TransferNumber, Duplicate = true
        }),
        TransferResult.InsufficientStock s => Results.Json(new
        {
            Error = "InsufficientStock", s.Message,
            Items = s.Lines.Select(l => new { l.ProductId, l.ProductCode, l.ProductName, l.Requested, l.Available, l.BranchId, l.BranchCode })
        }, statusCode: StatusCodes.Status409Conflict),
        TransferResult.Invalid v => Results.Json(new { Error = v.Code, v.Message, v.Details }, statusCode: StatusCodes.Status400BadRequest),
        _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
    };
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

tenant.MapGet("/stock-transfers", async (int companyId, int? branchId, int? take, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var q = db.StockTransfers.AsNoTracking().AsQueryable();
    if (branchId is int b) q = q.Where(t => t.FromBranchId == b || t.ToBranchId == b);
    return Results.Ok(await q.OrderByDescending(t => t.StockTransferId).Take(Math.Clamp(take ?? 200, 1, 1000))
        .Select(t => new
        {
            t.StockTransferId, t.TransferNumber, t.Status, t.CreatedAt, t.CompletedAt, t.CreatedByName, t.Notes,
            t.FromBranchId, FromBranchCode = t.FromBranch!.BranchCode, t.ToBranchId, ToBranchCode = t.ToBranch!.BranchCode,
            TotalUnits = t.Items.Sum(i => i.Quantity),
            Items = t.Items.Select(i => new { i.ProductId, i.Product!.ProductCode, i.Product.ProductName, i.Quantity })
        }).ToListAsync());
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

// Phase 8B: stock movement history (audit). Manager/Admin. Phase 8C: ?branchId= (NULL-branch history counts as MAIN).
tenant.MapGet("/stock-movements", async (
    int companyId, int? productId, int? orderId, int? branchId, int? take, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var q = db.StockMovements.AsNoTracking().AsQueryable();
    if (productId is int p) q = q.Where(m => m.ProductId == p);
    if (orderId is int o) q = q.Where(m => m.OrderId == o);
    if (branchId is int br) q = q.Where(m => (m.BranchId ?? BranchDefaults.MainBranchId) == br);
    return Results.Ok(await q.OrderByDescending(m => m.StockMovementId)
        .Take(Math.Clamp(take ?? 200, 1, 1000))
        .Select(m => new
        {
            m.StockMovementId, m.OccurredAt, m.ProductId, ProductCode = m.Product!.ProductCode, m.BranchId, m.Bucket,
            m.MovementType, m.QuantityChange, m.QuantityBefore, m.QuantityAfter, m.OrderId, m.SourceType, m.SourceId,
            m.PerformedByName, m.Reason
        }).ToListAsync());
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

tenant.MapPost("/suppliers", async (
    int companyId, Supplier supplier, ITenantCrmDbContextFactory tenantFactory) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    tenantDb.Suppliers.Add(supplier);
    await tenantDb.SaveChangesAsync();
    return Results.Ok(new { Message = "Supplier added successfully!", SupplierId = supplier.SupplierId });
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

tenant.MapGet("/suppliers", async (
    int companyId, ITenantCrmDbContextFactory tenantFactory) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    return Results.Ok(await tenantDb.Suppliers.ToListAsync());
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

// Phase 8B: stock changes go through InventoryLedger (transaction + StockMovement record).
tenant.MapPost("/inventory", async (
    int companyId, Inventory inventory, ITenantCrmDbContextFactory tenantFactory,
    InventoryLedger ledger, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    // Phase 8C: first stock record for a product is placed at MAIN.
    var result = await ledger.SetStockAsync(tenantDb, BranchDefaults.MainBranchId, inventory.ProductId, inventory.QuantityOnHand,
        inventory.ReorderLevel, null, createOnly: true, new StockActor(me.UserId, me.DisplayName ?? me.Email), ct);
    return result switch
    {
        StockSetResult.Ok ok => Results.Ok(new { Message = "Inventory updated successfully!", ok.InventoryId }),
        StockSetResult.Invalid v => Results.BadRequest(v.Message),
        StockSetResult.NotFound n => Results.NotFound(n.Message),
        StockSetResult.Conflict c => Results.Conflict(c.Message),
        _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
    };
}).RequireAuthorization(Policies.TenantManagerOrAdmin);


// Phase 4: validated product and inventory operations (existing database schema).
tenant.MapPut("/products/{id:int}", async (int companyId, int id, Product input, ITenantCrmDbContextFactory factory) =>
{
    if (string.IsNullOrWhiteSpace(input.ProductCode) || string.IsNullOrWhiteSpace(input.ProductName) || input.UnitPrice < 0)
        return Results.BadRequest("Product code/name are required and price must be non-negative.");
    await using var db = await factory.CreateAsync(companyId);
    var item = await db.Products.FindAsync(id);
    if (item == null) return Results.NotFound();
    if (await db.Products.AnyAsync(x => x.ProductCode == input.ProductCode && x.ProductId != id))
        return Results.Conflict("Product code already exists.");
    item.ProductCode = input.ProductCode.Trim(); item.ProductName = input.ProductName.Trim();
    item.UnitPrice = input.UnitPrice; item.IsActive = input.IsActive;
    await db.SaveChangesAsync(); return Results.Ok(item);
}).RequireAuthorization(Policies.TenantManagerOrAdmin);
tenant.MapDelete("/products/{id:int}", async (int companyId, int id, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var item = await db.Products.FindAsync(id);
    if (item == null) return Results.NotFound();
    // Archive rather than deleting historical sales or inventory references.
    item.IsActive = false; await db.SaveChangesAsync(); return Results.NoContent();
}).RequireAuthorization(Policies.TenantManagerOrAdmin);
tenant.MapGet("/inventory", async (int companyId, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    return Results.Ok(await db.Inventories.AsNoTracking().Select(x => new {
        x.InventoryId, x.ProductId, ProductCode = x.Product!.ProductCode,
        ProductName = x.Product.ProductName, x.QuantityOnHand, x.ReorderLevel,
        x.LastUpdatedAt
    }).OrderBy(x => x.ProductName).ToListAsync());
});
// Phase 8C: Set Stock counts ONE branch (?branchId=, default MAIN). The company total changes by the same delta.
tenant.MapPut("/inventory/{productId:int}", async (int companyId, int productId, int? branchId, InventoryUpdate request, ITenantCrmDbContextFactory factory,
    InventoryLedger ledger, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user, CancellationToken ct) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var me = await resolver.ResolveAsync(user);
    var result = await ledger.SetStockAsync(db, branchId, productId, request.QuantityOnHand, request.ReorderLevel,
        request.Reason, createOnly: false, new StockActor(me.UserId, me.DisplayName ?? me.Email), ct, request.ExpectedQuantity);
    return result switch
    {
        StockSetResult.Ok ok => Results.Ok(new { ok.InventoryId, ok.ProductId, ok.BranchId, ok.BranchQuantity, ok.QuantityOnHand, ok.ReorderLevel, ok.Change }),
        StockSetResult.Invalid v => Results.BadRequest(v.Message),
        StockSetResult.NotFound n => Results.NotFound(n.Message),
        StockSetResult.Conflict c => Results.Conflict(c.Message),
        _ => Results.StatusCode(StatusCodes.Status500InternalServerError)
    };
}).RequireAuthorization(Policies.TenantManagerOrAdmin);
tenant.MapGet("/inventory/summary", async (int companyId, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var products = await db.Products.CountAsync(x => x.IsActive);
    var lowStock = await db.Inventories.CountAsync(x => x.Product!.IsActive && x.QuantityOnHand <= x.ReorderLevel);
    return Results.Ok(new { products, lowStock });
});

// Phase 7: read-only reports backed by the existing tenant tables.
// After SeparateComplaints migration, reports read the dedicated Complaints table.
tenant.MapGet("/reports/overview", async (
    int companyId, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var activeProducts = await db.Products.CountAsync(p => p.IsActive);
    var customers = await db.Customers.CountAsync();
    var orders = await db.Orders.CountAsync();
    // Phase 8D: out-for-delivery orders are still paid sales; Cancelled / DeliveryRejected are excluded.
    var paidSales = await db.Orders.Where(o => o.Status == "Paid" || o.Status == "Delivered" || o.Status == "OutForDelivery")
        .SumAsync(o => (decimal?)o.TotalAmount) ?? 0m;
    var complaints = await db.Complaints.CountAsync();
    var openComplaints = await db.Complaints.CountAsync(i => i.Status == "Open");
    var lowStock = await db.Inventories.CountAsync(i => i.Product != null && i.Product.IsActive &&
        i.QuantityOnHand > 0 && i.QuantityOnHand <= i.ReorderLevel);
    var outOfStock = await db.Products.CountAsync(p => p.IsActive &&
        !db.Inventories.Any(i => i.ProductId == p.ProductId && i.QuantityOnHand > 0));
    // Phase 10: company rating = average of the star ratings customers actually gave on feedback
    // (unrated feedback is ignored). Each tenant database holds only its own company's feedback.
    var rated = db.Inquiries.Where(i => i.Type == "Feedback" && i.Rating != null);
    var ratingCount = await rated.CountAsync();
    decimal? ratingAverage = ratingCount == 0 ? null
        : Math.Round((decimal)await rated.SumAsync(i => i.Rating!.Value) / ratingCount, 2, MidpointRounding.AwayFromZero);
    return Results.Ok(new { activeProducts, customers, orders, paidSales, complaints, openComplaints, lowStock, outOfStock, ratingAverage, ratingCount });
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

tenant.MapGet("/reports/inventory", async (
    int companyId, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var rows = await db.Products.AsNoTracking().Where(p => p.IsActive)
        .Select(p => new {
            p.ProductId, p.ProductCode, p.ProductName,
            QuantityOnHand = db.Inventories.Where(i => i.ProductId == p.ProductId)
                .Select(i => (decimal?)i.QuantityOnHand).FirstOrDefault() ?? 0m,
            ReorderLevel = db.Inventories.Where(i => i.ProductId == p.ProductId)
                .Select(i => (decimal?)i.ReorderLevel).FirstOrDefault() ?? 0m
        }).OrderBy(p => p.ProductName).ToListAsync();
    return Results.Ok(rows.Select(p => new {
        p.ProductId, p.ProductCode, p.ProductName, p.QuantityOnHand, p.ReorderLevel,
        Status = p.QuantityOnHand <= 0 ? "OUT OF STOCK" :
                 p.QuantityOnHand <= p.ReorderLevel ? "LOW STOCK" : "IN STOCK"
    }));
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

tenant.MapGet("/reports/complaints", async (
    int companyId, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    return Results.Ok(await db.Complaints.AsNoTracking()
        .OrderByDescending(i => i.CreatedAt)
        .Select(i => new { i.ComplaintId, i.CustomerName, i.Subject, i.Status, i.CreatedAt })
        .ToListAsync());
}).RequireAuthorization(Policies.TenantManagerOrAdmin);

tenant.MapGet("/reports/sales", async (
    int companyId, ITenantCrmDbContextFactory factory, AccessResolver resolver, System.Security.Claims.ClaimsPrincipal user) =>
{
    await using var db = await factory.CreateAsync(companyId);
    var scope = await CustomerScope.AuthorizedIdsAsync(db, await resolver.ResolveAsync(user));
    return Results.Ok(await db.Orders.AsNoTracking().Where(o => scope == null || scope.Contains(o.CustomerId))
        .OrderByDescending(o => o.OrderDate)
        .Select(o => new { o.OrderId, o.CustomerId, o.OrderDate, o.Status, o.TotalAmount, o.BranchId })
        .ToListAsync());
}); // any tenant role: the order list used by the Sales screen (Manager/Admin: full sales history; Staff: authorized customers)
// Phase 9: overview / inventory / complaints reports are Manager or Admin ("generate reports and analytics");
// the Admin business dashboard stays Admin-only in the desktop client.

// Phase 8A: refuse to start if any /tenant or /platform route is missing its policy.
app.AssertRouteProtection();

app.Run();

// Records must stay at the very bottom
// Phase 8B: optional ClientRequestId = idempotency key (the desktop client always sends one).
// Phase 8C: optional BranchId = selling branch (default MAIN).
public record CreateOrderRequest(int CustomerId, List<CreateOrderItemRequest>? Items, Guid? ClientRequestId = null, int? BranchId = null);
public record BranchRequest(string? BranchCode, string? BranchName, string? Address);
// Phase 8D
public record ReasonRequest(string? Reason);
public record CreateReturnRequest(int OrderId, string? ReturnType, string? Reason, List<ReturnLineRequest>? Items, Guid? ClientRequestId = null);
public record ReceiveReturnRequest(int ReceivingBranchId);
public record InspectReturnRequest(List<InspectLineRequest>? Items);
public record DecideReturnRequest(string? Action, string? Reason = null, int? SupplierId = null, string? Reference = null);
public record CreateTransferRequest(int FromBranchId, int ToBranchId, List<CreateOrderItemRequest>? Items, string? Notes = null, Guid? ClientRequestId = null);

public static class BranchInput
{
    private static readonly System.Text.RegularExpressions.Regex CodePattern = new("^[A-Z0-9][A-Z0-9_-]{1,19}$");

    public static (string? Code, string? Name, string? Address, string? Error) Normalize(BranchRequest request)
    {
        var code = request.BranchCode?.Trim().ToUpperInvariant() ?? "";
        var name = request.BranchName?.Trim() ?? "";
        var address = string.IsNullOrWhiteSpace(request.Address) ? null : request.Address.Trim();
        if (!CodePattern.IsMatch(code))
            return (null, null, null, "Branch code must be 2-20 characters: letters, digits, '-' or '_' (e.g. DVO-01).");
        if (name.Length is 0 or > 150) return (null, null, null, "Branch name is required (max 150 characters).");
        if (address is { Length: > 300 }) return (null, null, null, "Address may be at most 300 characters.");
        return (code, name, address, null);
    }
}
public record CreateOrderItemRequest(int ProductId, int Quantity);
public record UpdateStatusRequest(string Status);
// Phase 8C: ReorderLevel optional (company-wide); null keeps the current value.
// Phase 8D UI: optional ExpectedQuantity = branch quantity shown to the user (stale -> 409, nothing saved).
public record InventoryUpdate(decimal QuantityOnHand, decimal? ReorderLevel, string? Reason = null, decimal? ExpectedQuantity = null);
