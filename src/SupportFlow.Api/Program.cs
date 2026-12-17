using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using SupportFlow.Api;
using SupportFlow.Core;
using SupportFlow.Infrastructure;

var bootstrap = args is ["--bootstrap-demo"];
var builder = WebApplication.CreateBuilder(bootstrap ? [] : args);
if (bootstrap)
{
    if (!builder.Environment.IsProduction())
        throw new InvalidOperationException("A preparação da demonstração exige o ambiente Production.");
    await DemoBootstrap.RunAsync(builder.Configuration);
    return;
}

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
services.AddScoped<IAdministrationStore, AdministrationStore>();
services.AddSingleton(sp => new AttachmentStorage(
    sp.GetRequiredService<IConfiguration>()["Attachments:Directory"]
        ?? Path.Combine(sp.GetRequiredService<IHostEnvironment>().ContentRootPath, ".supportflow-files"),
    sp.GetRequiredService<ILogger<AttachmentStorage>>()));
services.AddSingleton<JwtTokens>();
services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .Configure<JwtTokens>((options, tokens) => tokens.Configure(options));
services.AddAuthorization();

services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new OpenApiInfo { Title = "SupportFlow", Version = "v1" });
    o.DescribeAllParametersInCamelCase();
    o.SupportNonNullableReferenceTypes();
    o.SchemaFilter<RequestSchemaFilter>();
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
else
{
    // Fail before serving requests if the signing key or persistent directory is missing.
    _ = app.Services.GetRequiredService<JwtTokens>();
    var directory = app.Configuration["Attachments:Directory"];
    if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        throw new InvalidOperationException("Configure Attachments__Directory com um caminho absoluto.");
    Directory.CreateDirectory(directory);
}

await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<AttachmentStorage>()
        .RecoverAsync(scope.ServiceProvider.GetRequiredService<SupportFlowDb>(), CancellationToken.None);
}

app.UseExceptionHandler(handler => handler.Run(context =>
    ApiErrors.WriteAsync(context, 500, "INTERNAL_ERROR", "Falha inesperada ao processar a requisição.")));
// Container Apps terminates TLS and blocks insecure ingress before traffic reaches Kestrel.
if (!app.Configuration.GetValue<bool>("Hosting:HttpsAtIngress"))
    app.UseHttpsRedirection();
app.UseStatusCodePages(status => status.HttpContext.Response.StatusCode switch
{
    415 => ApiErrors.WriteAsync(status.HttpContext, 415, "UNSUPPORTED_MEDIA_TYPE", "Tipo de conteúdo não aceito."),
    413 => ApiErrors.WriteAsync(status.HttpContext, 413, "FILE_TOO_LARGE", "Envio acima do tamanho permitido."),
    _ => Task.CompletedTask
});
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.Run();

public partial class Program;
