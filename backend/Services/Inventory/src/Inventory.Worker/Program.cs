using Inventory.Worker;

var builder = WebApplication.CreateBuilder(args);
builder.AddInventoryWorker();

var app = builder.Build();

// `dotnet Inventory.Worker.dll --migrate`: the INVENTORY EF migrations, then the HF_ objects, and exit. The Helm chart runs it as
// the worker release's pre-install/pre-upgrade Job (docs/plans/BACKGROUND-JOBS-PLAN.md §13, J4 "As built").
if (args.Contains("--migrate", StringComparer.Ordinal))
{
    await app.Services.MigrateAsync();
    return;
}

if (app.Environment.IsDevelopment())
{
    // Dev convenience, like Inventory.Api: bring the schema and the job storage up to date on start.
    await app.Services.MigrateAsync();
}

app.UseInventoryWorker();
app.Run();
