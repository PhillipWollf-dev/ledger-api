using System.Text.Json;
using System.Text.Json.Serialization;
using Ledger.Api;
using Ledger.Api.Data;
using Ledger.Api.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// ---- Services (dependency injection) ----

builder.Services.AddDbContext<LedgerDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Ledger")
        ?? throw new InvalidOperationException("Connection string 'Ledger' is not set.")));

// Scoped = one per HTTP request, the same lifetime as the DbContext they use.
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<JournalService>();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddControllers().AddJsonOptions(o => ConfigureJson(o.JsonSerializerOptions));
builder.Services.ConfigureHttpJsonOptions(o => ConfigureJson(o.SerializerOptions)); // used by the OpenAPI document
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<LedgerRuleExceptionHandler>();
builder.Services.AddOpenApi();

var app = builder.Build();

// ---- Middleware pipeline: runs in this order for every request ----

app.UseExceptionHandler();
app.UseStatusCodePages(); // gives bare 404s and similar a JSON body too

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(o => o.SwaggerEndpoint("/openapi/v1.json", "Ledger API")); // /swagger
}
else
{
    app.UseHttpsRedirection();
}

app.MapControllers();

app.Run();

static void ConfigureJson(JsonSerializerOptions json)
{
    // "Debit", not 0. Numbers are refused so an unknown value can't slip in.
    json.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
    json.NumberHandling = JsonNumberHandling.Strict;
}

/// <summary>Public so the integration tests can start the real app.</summary>
public partial class Program;
