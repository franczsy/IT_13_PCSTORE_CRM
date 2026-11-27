using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PrintConnect.domain.entities;
using PrintConnect.domain.Entities;
using PrintConnect.infrastructure.Data;
using Printcconnect.api.Provisioning;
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
app.Use(async (context, next) =>
{
    try { await next(); }
    catch (TenantUnavailableException ex) when (!context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsync(ex.Message);
    }
});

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
secured.MapGet("/auth/check", (System.Security.Claims.ClaimsPrincipal user) =>
    Results.Ok(new { authenticated = user.Identity?.IsAuthenticated == true }));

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

platform.MapPost("/companies", async (CreateCompanyRequest request, MasterCrmDbContext db,
    System.Security.Claims.ClaimsPrincipal user, HttpContext http) =>
{
    var company = request.Company;
    var companyDb = request.CompanyDb;
    company.CompanyId = 0;               // never trust client-supplied keys
    companyDb.CompanyDatabaseId = 0;

    await using var tx = await db.Database.BeginTransactionAsync();
    db.Companies.Add(company);
    await db.SaveChangesAsync();

    companyDb.CompanyId = company.CompanyId;
    db.CompanyDatabases.Add(companyDb);
    PlatformAudit.Add(db, "Company.Created", true,
        user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, user.Identity?.Name,
        "Company", company.CompanyId.ToString(), company.CompanyId,
        new { company.CompanyCode, company.CompanyName, companyDb.ServerName, companyDb.DatabaseName },
        http.Connection.RemoteIpAddress?.ToString());
    await db.SaveChangesAsync();
    await tx.CommitAsync();

    return Results.Ok(new { Message = "Company created successfully!", CompanyId = company.CompanyId });
});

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

    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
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

tenant.MapPut("/complaints/{id:int}/status", async (
    int companyId, int id, UpdateStatusRequest request, ITenantCrmDbContextFactory factory) =>
{
    if (request.Status is not ("Open" or "In Progress" or "Resolved"))
        return Results.BadRequest("Status must be Open, In Progress, or Resolved.");
    await using var db = await factory.CreateAsync(companyId);
    var complaint = await db.Complaints.FindAsync(id);
    if (complaint == null) return Results.NotFound();
    complaint.Status = request.Status;
    await db.SaveChangesAsync();
    return Results.Ok(complaint);
});

tenant.MapPost("/customers", async (
    int companyId, Customer customer, ITenantCrmDbContextFactory tenantFactory) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    tenantDb.Customers.Add(customer);
    await tenantDb.SaveChangesAsync();
    return Results.Ok(new { Message = "Customer added successfully!", CustomerId = customer.CustomerId });
});

tenant.MapGet("/customers", async (
    int companyId, ITenantCrmDbContextFactory tenantFactory) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    return Results.Ok(await tenantDb.Customers.ToListAsync());
});

tenant.MapPost("/orders", async (
    int companyId, CreateOrderRequest request, ITenantCrmDbContextFactory tenantFactory) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);

    var customer = await tenantDb.Customers.FindAsync(request.CustomerId);
    if (customer == null) return Results.BadRequest("Customer not found.");

    var order = new Order
    {
        CustomerId = request.CustomerId,
        OrderDate = DateTime.UtcNow,
        Status = "Paid"
    };

    decimal totalAmount = 0;

    foreach (var item in request.Items)
    {
        var product = await tenantDb.Products.FindAsync(item.ProductId);
        if (product == null) return Results.BadRequest($"Product with ID {item.ProductId} not found.");

        order.OrderItems.Add(new OrderItem
        {
            ProductId = product.ProductId,
            Quantity = item.Quantity,
            UnitPrice = product.UnitPrice
        });

        totalAmount += product.UnitPrice * item.Quantity;
    }

    order.TotalAmount = totalAmount;

    tenantDb.Orders.Add(order);
    await tenantDb.SaveChangesAsync();

    return Results.Ok(new { Message = "Order created successfully!", OrderId = order.OrderId, TotalAmount = order.TotalAmount });
});

tenant.MapGet("/orders", async (
    int companyId, ITenantCrmDbContextFactory tenantFactory) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    var orders = await tenantDb.Orders
        .Include(o => o.Customer)
        .Include(o => o.OrderItems)
            .ThenInclude(oi => oi.Product)
        .OrderByDescending(o => o.OrderDate)
        .ToListAsync();
    return Results.Ok(orders);
});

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

tenant.MapPost("/inventory", async (
    int companyId, Inventory inventory, ITenantCrmDbContextFactory tenantFactory) =>
{
    await using var tenantDb = await tenantFactory.CreateAsync(companyId);
    if (inventory.QuantityOnHand < 0 || inventory.ReorderLevel < 0)
        return Results.BadRequest("Stock and reorder level cannot be negative.");
    if (!await tenantDb.Products.AnyAsync(x => x.ProductId == inventory.ProductId))
        return Results.NotFound("Product not found.");
    var existingInventory = await tenantDb.Inventories.FirstOrDefaultAsync(x => x.ProductId == inventory.ProductId);
    if (existingInventory != null) return Results.Conflict("Inventory exists. Use PUT /inventory/{productId} instead.");
    tenantDb.Inventories.Add(inventory);
    await tenantDb.SaveChangesAsync();
    return Results.Ok(new { Message = "Inventory updated successfully!", InventoryId = inventory.InventoryId });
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
tenant.MapPut("/inventory/{productId:int}", async (int companyId, int productId, InventoryUpdate request, ITenantCrmDbContextFactory factory) =>
{
    if (request.QuantityOnHand < 0 || request.ReorderLevel < 0)
        return Results.BadRequest("Stock and reorder level cannot be negative.");
    await using var db = await factory.CreateAsync(companyId);
    if (!await db.Products.AnyAsync(x => x.ProductId == productId && x.IsActive))
        return Results.NotFound("Active product not found.");
    var row = await db.Inventories.FirstOrDefaultAsync(x => x.ProductId == productId);
    if (row == null) { row = new Inventory { ProductId = productId }; db.Inventories.Add(row); }
    row.QuantityOnHand = request.QuantityOnHand;
    row.ReorderLevel = request.ReorderLevel;
    row.LastUpdatedAt = DateTime.UtcNow;
    await db.SaveChangesAsync(); return Results.Ok(new { row.InventoryId, row.ProductId, row.QuantityOnHand, row.ReorderLevel });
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
    var paidSales = await db.Orders.Where(o => o.Status == "Paid" || o.Status == "Delivered")
        .SumAsync(o => (decimal?)o.TotalAmount) ?? 0m;
    var complaints = await db.Complaints.CountAsync();
    var openComplaints = await db.Complaints.CountAsync(i => i.Status == "Open");
    var lowStock = await db.Inventories.CountAsync(i => i.Product != null && i.Product.IsActive &&
        i.QuantityOnHand > 0 && i.QuantityOnHand <= i.ReorderLevel);
    var outOfStock = await db.Products.CountAsync(p => p.IsActive &&
        !db.Inventories.Any(i => i.ProductId == p.ProductId && i.QuantityOnHand > 0));
    return Results.Ok(new { activeProducts, customers, orders, paidSales, complaints, openComplaints, lowStock, outOfStock });
}).RequireAuthorization(Policies.TenantAdmin);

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
}).RequireAuthorization(Policies.TenantAdmin);

tenant.MapGet("/reports/complaints", async (
    int companyId, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    return Results.Ok(await db.Complaints.AsNoTracking()
        .OrderByDescending(i => i.CreatedAt)
        .Select(i => new { i.ComplaintId, i.CustomerName, i.Subject, i.Status, i.CreatedAt })
        .ToListAsync());
}).RequireAuthorization(Policies.TenantAdmin);

tenant.MapGet("/reports/sales", async (
    int companyId, ITenantCrmDbContextFactory factory) =>
{
    await using var db = await factory.CreateAsync(companyId);
    return Results.Ok(await db.Orders.AsNoTracking().OrderByDescending(o => o.OrderDate)
        .Select(o => new { o.OrderId, o.CustomerId, o.OrderDate, o.Status, o.TotalAmount })
        .ToListAsync());
}); // any tenant role: this is the order list used by the Sales screen (Staff: sales and orders)

// Phase 8A: refuse to start if any /tenant or /platform route is missing its policy.
app.AssertRouteProtection();

app.Run();

// Records must stay at the very bottom
public record CreateCompanyRequest(Company Company, CompanyDatabase CompanyDb);
public record CreateOrderRequest(int CustomerId, List<CreateOrderItemRequest> Items);
public record CreateOrderItemRequest(int ProductId, int Quantity);
public record UpdateStatusRequest(string Status);
public record InventoryUpdate(decimal QuantityOnHand, decimal ReorderLevel);
