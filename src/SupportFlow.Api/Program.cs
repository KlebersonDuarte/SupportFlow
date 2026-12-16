using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using SupportFlow.Api;
using SupportFlow.Core;
using SupportFlow.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)))
    .ConfigureApiBehaviorOptions(o =>
    {
        o.SuppressMapClientErrors = true;
        o.InvalidModelStateResponseFactory = ApiErrors.Validation;
    });
services.AddDbContext<SupportFlowDb>((sp, options) =>
    options.UseSqlServer(sp.GetRequiredService<IConfiguration>().GetConnectionString("SupportFlow")
        ?? throw new InvalidOperationException("Configure ConnectionStrings__SupportFlow.")));
services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
services.AddScoped<CurrentAccount>();
services.AddScoped<ITicketStore, TicketStore>();
services.AddSingleton<JwtTokens>();
services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<JwtTokens>((options, tokens) => tokens.Configure(options));
services.AddAuthorization();

services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo { Title = "SupportFlow", Version = "v1" });
    o.OperationFilter<SwaggerAccessFilter>();
    o.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http, Scheme = "bearer", BearerFormat = "JWT",
        Description = "Cole somente o accessToken recebido no login."
    });
    o.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
    });
});

var app = builder.Build();
if (app.Environment.IsDevelopment())
{
    var password = app.Configuration["Seed:Password"];
    if (string.IsNullOrWhiteSpace(password))
        throw new InvalidOperationException("Configure Seed__Password para inicialização local.");
    await DevelopmentSeed.InitializeAsync(app.Services, password);
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseExceptionHandler(handler => handler.Run(context =>
    ApiErrors.WriteAsync(context, 500, "INTERNAL_ERROR", "Falha inesperada ao processar a requisição.")));
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();

public partial class Program;
