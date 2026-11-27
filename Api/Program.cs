using System.Security.Claims;

var builder = WebApplication.CreateBuilder(args);
Accounts.Configure(builder);
var app = builder.Build();
Accounts.HandleErrors(app);
app.UseAuthentication();
app.UseAuthorization();

var db = new Database(builder.Configuration["Clothing:Database"] ?? Path.Combine(AppContext.BaseDirectory, "data", "clothing.db"),
    File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema.sql")));
var managerPassword = builder.Configuration["Clothing:ManagerPassword"];
if (!string.IsNullOrWhiteSpace(managerPassword))
{
    Accounts.Validate("manager", managerPassword);
    db.Write(sql => sql.Execute("""
        INSERT OR IGNORE INTO users(login,login_key,password_hash,phone,address,role) VALUES(?,?,?,?,?,?)
        """, "manager", "MANAGER", Accounts.Hash("manager", managerPassword), "", "", "Manager"));
}

app.MapGet("/", () => Results.Ok(new { service = "Clothing API" }));
Accounts.MapLogin(app, db);
Accounts.MapProfile(app);
app.MapPost("/api/auth/register", (RegisterRequest input) =>
{
    string login = Accounts.Validate(input.Login, input.Password);
    string phone = input.Phone?.Trim() ?? "";
    string address = input.Address?.Trim() ?? "";
    if (phone.Length is < 7 or > 25 || phone.Count(char.IsDigit) < 7 || address.Length is < 5 or > 250)
        throw new ApiError(400, "Укажите телефон и адрес доставки.");
    if (login.Equals("manager", StringComparison.OrdinalIgnoreCase))
        throw new ApiError(409, "Этот логин зарезервирован.");
    var hash = Accounts.Hash(login, input.Password!);
    var id = db.Write(sql =>
    {
        Accounts.Unique(sql, login);
        sql.Execute("INSERT INTO users(login,login_key,password_hash,phone,address,role) VALUES(?,?,?,?,?,?)",
            login, Accounts.Key(login), hash, phone, address, "Customer");
        return sql.LastId;
    });
    return Results.Json(new { id, login, role = "Customer" }, statusCode: 201);
});

app.MapGet("/api/clothing", (string? search) => Results.Ok(db.Read(sql =>
    sql.Query("""
        SELECT p.*, t.name AS type FROM products p JOIN clothing_types t ON t.id=p.type_id
        WHERE instr(p.search_name,?) > 0 OR ? = '' ORDER BY p.id
        """, (search ?? "").Trim().ToUpperInvariant(), (search ?? "").Trim())
       .Select(p => new
       {
           id = p.Int("id"), name = p.Text("name"), price = p.Long("price_cents") / 100m,
           description = p.Text("description"), purchaseCount = p.Int("purchase_count"),
           type = p.Text("type"), available = p.Bool("available"),
           sizes = sql.Query("""
               SELECT s.id,s.label,s.number,x.quantity FROM stock x JOIN sizes s ON s.id=x.size_id
               WHERE x.product_id=? ORDER BY s.number
               """, p.Int("id")).Select(s => new { id = s.Int("id"), label = s.Text("label"),
                   number = s.Int("number"), quantity = s.Int("quantity") }).ToArray()
       }).ToArray())));

var orders = app.MapGroup("/api/orders").RequireAuthorization();
orders.MapPost("/", (OrderRequest input, ClaimsPrincipal user) =>
{
    if (input.Items is null || input.Items.Length is < 1 or > 100 ||
        input.Items.Any(item => item is null || item.ProductId <= 0 || item.SizeId <= 0 || item.Quantity is < 1 or > 1000))
        throw new ApiError(400, "Укажите товар, размер и положительное количество.");
    var grouped = input.Items.GroupBy(i => (i.ProductId, i.SizeId))
        .Select(g => new OrderItem(g.Key.ProductId, g.Key.SizeId, g.Sum(i => i.Quantity))).ToArray();

    var order = db.Write(sql =>
    {
        sql.Execute("INSERT INTO orders(created_at,status,user_id) VALUES(?,?,?)",
            DateTimeOffset.UtcNow.ToString("O"), "Placed", Accounts.Id(user));
        long id = sql.LastId;
        foreach (var item in grouped)
        {
            var stock = sql.One("""
                SELECT p.available,p.price_cents,s.quantity FROM stock s JOIN products p ON p.id=s.product_id
                WHERE s.product_id=? AND s.size_id=?
                """, item.ProductId, item.SizeId);
            if (stock is null || !stock.Bool("available") || stock.Int("quantity") < item.Quantity)
                throw new ApiError(409, $"Товар {item.ProductId} в размере {item.SizeId} недоступен в нужном количестве.");
            sql.Execute("UPDATE stock SET quantity=quantity-? WHERE product_id=? AND size_id=?",
                item.Quantity, item.ProductId, item.SizeId);
            sql.Execute("UPDATE products SET purchase_count=purchase_count+? WHERE id=?", item.Quantity, item.ProductId);
            sql.Execute("INSERT INTO order_items VALUES(?,?,?,?,?)", id, item.ProductId, item.SizeId,
                item.Quantity, stock.Long("price_cents"));
        }
        return MapOrder(sql, GetOrder(sql, id));
    });
    return Results.Created($"/api/orders/{order.Id}", order);
});
orders.MapGet("/", (string? status, int? customerId, ClaimsPrincipal user) =>
{
    var manager = user.IsInRole("Manager");
    if (customerId is not null && customerId <= 0) throw new ApiError(400, "Некорректный ID покупателя.");
    if (!manager && customerId is not null && customerId != Accounts.Id(user)) return Results.Forbid();
    if (status is not null) ValidateStatus(status);
    var owner = manager ? customerId : Accounts.Id(user);
    return Results.Ok(db.Read(sql => sql.Query("""
        SELECT * FROM orders WHERE (? IS NULL OR user_id=?) AND (? IS NULL OR status=?) ORDER BY id DESC
        """, owner, owner, status, status).Select(row => MapOrder(sql, row)).ToArray()));
});
orders.MapGet("/{id:int}", (int id, ClaimsPrincipal user) => db.Read<IResult>(sql =>
{
    var row = GetOrder(sql, id);
    return user.IsInRole("Manager") || row.Int("user_id") == Accounts.Id(user)
        ? Results.Ok(MapOrder(sql, row)) : Results.Forbid();
}));

var managerOnly = app.MapGroup("/api").RequireAuthorization(policy => policy.RequireRole("Manager"));
managerOnly.MapPatch("/orders/{id:int}/status", (int id, StatusRequest input) =>
{
    ValidateStatus(input.Status);
    return Results.Ok(db.Write(sql =>
    {
        var old = GetOrder(sql, id).Text("status");
        if (old != input.Status && (old is "Cancelled" or "Completed"))
            throw new ApiError(409, "Завершённый или отменённый заказ закрыт.");
        if (old != "Cancelled" && input.Status == "Cancelled")
        {
            foreach (var item in sql.Query("SELECT * FROM order_items WHERE order_id=?", id))
            {
                sql.Execute("UPDATE stock SET quantity=quantity+? WHERE product_id=? AND size_id=?",
                    item.Int("quantity"), item.Int("product_id"), item.Int("size_id"));
                sql.Execute("UPDATE products SET purchase_count=purchase_count-? WHERE id=?",
                    item.Int("quantity"), item.Int("product_id"));
            }
        }
        sql.Execute("UPDATE orders SET status=? WHERE id=?", input.Status, id);
        return MapOrder(sql, GetOrder(sql, id));
    }));
});
managerOnly.MapPut("/clothing/{productId:int}/sizes/{sizeId:int}/stock", (int productId, int sizeId, StockRequest input) =>
{
    if (input.Quantity < 0) throw new ApiError(400, "Остаток не может быть отрицательным.");
    db.Write(sql =>
    {
        if (sql.Execute("UPDATE stock SET quantity=? WHERE product_id=? AND size_id=?", input.Quantity, productId, sizeId) == 0)
            throw new ApiError(404, "Товар такого размера не найден.");
        return 0;
    });
    return Results.NoContent();
});
managerOnly.MapPatch("/clothing/{id:int}/availability", (int id, AvailabilityRequest input) =>
{
    db.Write(sql =>
    {
        if (sql.Execute("UPDATE products SET available=? WHERE id=?", input.Available, id) == 0)
            throw new ApiError(404, "Товар не найден.");
        return 0;
    });
    return Results.NoContent();
});

app.Run();

static void ValidateStatus(string? status)
{
    if (status is not ("Placed" or "Processing" or "Shipped" or "Completed" or "Cancelled"))
        throw new ApiError(400, "Допустимые статусы: Placed, Processing, Shipped, Completed, Cancelled.");
}
static Row GetOrder(Sqlite sql, long id) => sql.One("SELECT * FROM orders WHERE id=?", id)
    ?? throw new ApiError(404, "Заказ не найден.");

static OrderView MapOrder(Sqlite sql, Row order)
{
    var items = sql.Query("""
        SELECT i.*,p.name,s.label,s.number FROM order_items i JOIN products p ON p.id=i.product_id
        JOIN sizes s ON s.id=i.size_id WHERE order_id=? ORDER BY product_id,size_id
        """, order.Int("id")).Select(i => new ItemView(i.Int("product_id"), i.Text("name"), i.Int("size_id"),
            i.Text("label"), i.Int("number"), i.Int("quantity"), i.Long("unit_price_cents") / 100m)).ToArray();
    return new(order.Int("id"), order.Text("created_at"), order.Text("status"), order.Int("user_id"),
        items, items.Sum(i => i.Quantity * i.UnitPrice));
}

record RegisterRequest(string? Login, string? Password, string? Phone, string? Address);
record OrderRequest(OrderItem[]? Items);
record OrderItem(int ProductId, int SizeId, int Quantity);
record StatusRequest(string? Status);
record StockRequest(int Quantity);
record AvailabilityRequest(bool Available);
record ItemView(int ProductId, string Name, int SizeId, string Size, int SizeNumber, int Quantity, decimal UnitPrice);
record OrderView(int Id, string CreatedAt, string Status, int CustomerId, ItemView[] Items, decimal Total);
