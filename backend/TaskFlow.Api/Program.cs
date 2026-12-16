using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TaskFlow.Api.Models;
using TaskFlow.Api.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using TaskFlow.Api.Hubs;
using TaskFlow.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// Database connection
var ConnectionString = builder.Configuration.GetConnectionString("DefaultConnection");
builder.Services.AddDbContext<AppDbContext>(options =>
{
    options.UseNpgsql(ConnectionString);
});

// Authentication
var issuer = builder.Configuration["Supabase:Issuer"]
    ?? throw new InvalidOperationException("Thiếu Supabase:Issuer");
var jwksUrl = $"{issuer}/.well-known/jwks.json";

var jwksHttp = new HttpClient();
JsonWebKeySet? jwks = null;
var jwksFetchedAt = DateTime.MinValue;
var jwksLock = new object();

IEnumerable<SecurityKey> ResolveSigningKeys(
    string token, SecurityToken securityToken, string kid, TokenValidationParameters parameters)
{
    lock (jwksLock)
    {
        var expired = DateTime.UtcNow - jwksFetchedAt > TimeSpan.FromHours(1);
        var unknownKid = jwks is not null && !string.IsNullOrEmpty(kid)
            && !jwks.Keys.Any(k => k.Kid == kid);

        // Tải lại khi chưa có, hết hạn cache, hoặc gặp kid mới (key vừa rotate)
        if (jwks is null || expired || unknownKid)
        {
            var json = jwksHttp.GetStringAsync(jwksUrl).GetAwaiter().GetResult();
            jwks = new JsonWebKeySet(json);
            jwksFetchedAt = DateTime.UtcNow;
        }
        return jwks.GetSigningKeys();
    }
}

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = false;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = issuer,

            ValidateAudience = true,
            ValidAudience = "authenticated",

            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromMinutes(1),

            ValidateIssuerSigningKey = true,
            IssuerSigningKeyResolver = ResolveSigningKeys,

            NameClaimType = "sub"
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                var accessToken = ctx.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(accessToken) &&
                    ctx.HttpContext.Request.Path.StartsWithSegments("/hubs/chat"))
                {
                    ctx.Token = accessToken;
                }
                return Task.CompletedTask;
            },
            OnAuthenticationFailed = ctx =>
            {
                Console.WriteLine($"[JWT] Failed: {ctx.Exception.Message}");
                return Task.CompletedTask;
            }
        };
    });

// Authorization & SignalR
builder.Services.AddAuthorization();
builder.Services.AddSingleton<PresenceTracker>();
builder.Services.AddSignalR();

// AI (Ollama local hoặc API OpenAI-compatible, đổi trong mục "Ai" của cấu hình)
builder.Services.Configure<TaskFlow.Api.Services.AiOptions>(builder.Configuration.GetSection("Ai"));
builder.Services.AddHttpClient<TaskFlow.Api.Services.AiClient>((sp, http) =>
{
    var ai = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TaskFlow.Api.Services.AiOptions>>().Value;
    http.Timeout = TimeSpan.FromSeconds(ai.TimeoutSeconds);
});
builder.Services.AddScoped<TaskFlow.Api.Services.TaskAnalyzer>();
builder.Services.AddScoped<TaskFlow.Api.Services.GroupAssistant>();

// Quét buổi sáng: nhắc việc trễ hạn / sắp hạn / quá tải (mục "DailyScan" của cấu hình)
builder.Services.Configure<TaskFlow.Api.Services.DailyScanOptions>(builder.Configuration.GetSection("DailyScan"));
builder.Services.AddScoped<TaskFlow.Api.Services.DailyScanner>();
builder.Services.AddHostedService<TaskFlow.Api.Services.DailyScanService>();

// controllers
builder.Services.AddControllers();

// cors
builder.Services.AddCors(options =>
{
    options.AddPolicy("VuePolicy", policy =>
    {
        policy
            .WithOrigins("http://localhost:5173")
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

// Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
    });

    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = new List<string>()
    });
});

var app = builder.Build();

if(app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// middleware

app.UseHttpsRedirection();

app.UseCors("VuePolicy");

app.UseAuthentication();

app.UseAuthorization();

app.MapControllers();
app.MapHub<ChatHub>("/hubs/chat");

app.Run();