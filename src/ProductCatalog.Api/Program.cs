using Microsoft.EntityFrameworkCore;
using ProductCatalog.Api.Data;
using ProductCatalog.Api.Models;
var builder = WebApplication.CreateBuilder(args);
// Configuration de la connexion SQL Server
var connectionString =
builder.Configuration.GetConnectionString("CatalogDbConnection");
builder.Services.AddDbContext<AppDbContext>(options =>
options.UseSqlServer(connectionString));
// Activation d'Endpoints API Explorer & Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
var app = builder.Build();
// Swagger activé pour tester l'API localement et dans le conteneur
app.UseSwagger();
app.UseSwaggerUI();
// Auto-création de la base de données au démarrage
// Ignorée en environnement "Testing" (les tests remplacent le provider EF)
if (!app.Environment.IsEnvironment("Testing"))
{
using (var scope = app.Services.CreateScope())
{
var db =
scope.ServiceProvider.GetRequiredService<AppDbContext>();
// Attend que la base soit disponible et crée le schéma
db.Database.EnsureCreated();
}
}
// 1. Endpoint d'observabilité / Healthcheck applicatif (Measurement- CALMS)
app.MapGet("/health", () => Results.Ok(new { status = "Healthy",
timestamp = DateTime.UtcNow }))
.WithName("HealthCheck");
// 2. Endpoints (listing des produits et ajout d’un produit)
app.MapGet("/api/get-all-products", async (AppDbContext db) =>
await db.Products.AsNoTracking().ToListAsync())
.WithName("GetAllProducts");
app.MapPost("/api/create-product", async (Product product, AppDbContext
db) =>
{
db.Products.Add(product);
await db.SaveChangesAsync();
return Results.Created($"/api/get-product/{product.Id}", product);
}).WithName("CreateProduct");

// Alias historiques conservés pour les tests et les clients du TP1
app.MapGet("/api/products", async (AppDbContext db) =>
await db.Products.AsNoTracking().ToListAsync())
.WithName("GetAllProductsLegacy");
app.MapPost("/api/products", async (Product product, AppDbContext
db) =>
{
db.Products.Add(product);
await db.SaveChangesAsync();
return Results.Created($"/api/get-product/{product.Id}", product);
}).WithName("CreateProductLegacy");

// 3. Récupération d'un produit par son identifiant
app.MapGet("/api/get-product/{id:int}", async (int id, AppDbContext db) =>
{
var product = await db.Products.AsNoTracking()
.FirstOrDefaultAsync(p => p.Id == id);

if (product is null)
{
return Results.NotFound(new
{
message = $"Aucun produit trouvé avec l'identifiant {id}."
});
}
return Results.Ok(product);
})
.WithName("GetProductById");

// Action de Suppression ajoutée par mon collaborateur
app.MapDelete("/api/products/{id:int}", async (int id, AppDbContext db) =>
{
var product = await db.Products.FindAsync(id);

if (product is null)
{
return Results.NotFound(new
{
message = $"Aucun produit trouvé avec l'identifiant {id}."
});
}
db.Products.Remove(product);
await db.SaveChangesAsync();
return Results.NoContent();
})
.WithName("DeleteProduct");
app.Run();

// Test des pull requests !!!

// Exposition du Program aux projets de tests (WebApplicationFactory<Program>)
public partial class Program { }