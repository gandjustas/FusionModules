namespace FusionModules.Analyzers.Tests.Fixtures;

/// <summary>
/// MultiShop <c>98391e8</c> and .NET-Microservices-Sample <c>6622f56</c>, the two solutions of the
/// trials the first fixtures left out: the programs verbatim, the services' other types as empty
/// declarations in their own namespaces.
/// </summary>
internal static class MultiShopAndMsSample
{
    /// <summary>MultiShop Catalog: the service's mapping profiles found by <c>Assembly.GetExecutingAssembly()</c> in <c>Program.cs</c>.</summary>
    public static FixtureProject[] MultiShopCatalog =>
    [
        new("MultiShop.Catalog", true, [],
            ("Program.cs", """
                using System.Reflection;
                using Microsoft.AspNetCore.Authentication.JwtBearer;
                using Microsoft.Extensions.Options;
                using MultiShop.Catalog.Services.AboutServices;
                using MultiShop.Catalog.Services.BrandServices;
                using MultiShop.Catalog.Services.CategoryServices;
                using MultiShop.Catalog.Services.ContactServices;
                using MultiShop.Catalog.Services.FeaturedServices;
                using MultiShop.Catalog.Services.FeaturedSliderServices;
                using MultiShop.Catalog.Services.OfferDiscountServices;
                using MultiShop.Catalog.Services.ProductDetailServices;
                using MultiShop.Catalog.Services.ProductImageServices;
                using MultiShop.Catalog.Services.ProductServices;
                using MultiShop.Catalog.Services.SpecialOfferServices;
                using MultiShop.Catalog.Settings;
                using Scalar.AspNetCore;

                var builder = WebApplication.CreateBuilder(args);

                builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
                {
                    options.Authority = builder.Configuration["IdentityServerUrl"];
                    options.RequireHttpsMetadata = false;
                    options.Audience = "ResourceCatalog";
                });

                builder.Services.AddScoped<ICategoryService, CategoryService>();
                builder.Services.AddScoped<IProductService, ProductService>();
                builder.Services.AddScoped<IProductDetailService, ProductDetailService>();
                builder.Services.AddScoped<IProductImageService, ProductImageService>();

                builder.Services.AddScoped<IFeaturedSliderService, FeaturedSliderService>();
                builder.Services.AddScoped<ISpecialOfferService, SpecialOfferService>();
                builder.Services.AddScoped<IFeaturedService, FeaturedService>();
                builder.Services.AddScoped<IOfferDiscountService, OfferDiscountService>();
                builder.Services.AddScoped<IBrandService, BrandService>();
                builder.Services.AddScoped<IAboutService, AboutService>();
                builder.Services.AddScoped<IContactService, ContactService>();

                builder.Services.AddAutoMapper(Assembly.GetExecutingAssembly());

                builder.Services.Configure<DatabaseSettings>(builder.Configuration.GetSection("DatabaseSettings"));
                builder.Services.AddScoped<IDatabaseSettings>(sp =>
                {
                    return sp.GetRequiredService<IOptions<DatabaseSettings>>().Value;
                });

                builder.Services.AddControllers();
                builder.Services.AddOpenApi();

                var app = builder.Build();

                if (app.Environment.IsDevelopment())
                {
                    app.MapOpenApi();
                    app.MapScalarApiReference();
                }

                app.UseHttpsRedirection();

                app.UseAuthentication();
                app.UseAuthorization();

                app.MapControllers();

                app.Run();
                """),
            ("Types.cs", """
                namespace MultiShop.Catalog.Services.AboutServices { public interface IAboutService { } public class AboutService : IAboutService { } }
                namespace MultiShop.Catalog.Services.BrandServices { public interface IBrandService { } public class BrandService : IBrandService { } }
                namespace MultiShop.Catalog.Services.CategoryServices { public interface ICategoryService { } public class CategoryService : ICategoryService { } }
                namespace MultiShop.Catalog.Services.ContactServices { public interface IContactService { } public class ContactService : IContactService { } }
                namespace MultiShop.Catalog.Services.FeaturedServices { public interface IFeaturedService { } public class FeaturedService : IFeaturedService { } }
                namespace MultiShop.Catalog.Services.FeaturedSliderServices { public interface IFeaturedSliderService { } public class FeaturedSliderService : IFeaturedSliderService { } }
                namespace MultiShop.Catalog.Services.OfferDiscountServices { public interface IOfferDiscountService { } public class OfferDiscountService : IOfferDiscountService { } }
                namespace MultiShop.Catalog.Services.ProductDetailServices { public interface IProductDetailService { } public class ProductDetailService : IProductDetailService { } }
                namespace MultiShop.Catalog.Services.ProductImageServices { public interface IProductImageService { } public class ProductImageService : IProductImageService { } }
                namespace MultiShop.Catalog.Services.ProductServices { public interface IProductService { } public class ProductService : IProductService { } }
                namespace MultiShop.Catalog.Services.SpecialOfferServices { public interface ISpecialOfferService { } public class SpecialOfferService : ISpecialOfferService { } }
                namespace MultiShop.Catalog.Settings
                {
                    public interface IDatabaseSettings { }
                    public class DatabaseSettings : IDatabaseSettings { }
                }
                """)),
    ];

    /// <summary>
    /// MultiShop Basket: a process-wide static changed and a local built before the builder, and a
    /// global authorization filter given to <c>AddControllers</c>.
    /// </summary>
    public static FixtureProject[] MultiShopBasket =>
    [
        new("MultiShop.Basket", true, [],
            ("Program.cs", """
                using System.IdentityModel.Tokens.Jwt;
                using Microsoft.AspNetCore.Authentication.JwtBearer;
                using Microsoft.AspNetCore.Authorization;
                using Microsoft.AspNetCore.Mvc.Authorization;
                using Microsoft.Extensions.Options;
                using MultiShop.Basket.LoginServices;
                using MultiShop.Basket.Services;
                using MultiShop.Basket.Settings;
                using Scalar.AspNetCore;

                var builder = WebApplication.CreateBuilder(args);

                var requireAuthorizePolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
                JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Remove("sub");

                builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
                {
                    options.Authority = builder.Configuration["IdentityServerUrl"];
                    options.RequireHttpsMetadata = false;
                    options.Audience = "ResourceBasket";
                });

                builder.Services.AddHttpContextAccessor();

                builder.Services.AddScoped<ILoginService, LoginService>();
                builder.Services.AddScoped<IBasketService, BasketService>();

                builder.Services.Configure<RedisSettings>(builder.Configuration.GetSection("RedisSettings"));
                builder.Services.AddSingleton<RedisService>(sp =>
                {
                    var redisSettings = sp.GetRequiredService<IOptions<RedisSettings>>().Value;
                    var redis = new RedisService(redisSettings.Host, redisSettings.Port);
                    redis.Connect();
                    return redis;
                });

                builder.Services.AddOpenApi();

                // Project level authorization
                builder.Services.AddControllers(opt =>
                {
                    opt.Filters.Add(new AuthorizeFilter(requireAuthorizePolicy));
                });

                var app = builder.Build();

                if (app.Environment.IsDevelopment())
                {
                    app.MapOpenApi();
                    app.MapScalarApiReference();
                }

                app.UseHttpsRedirection();

                app.UseAuthentication();
                app.UseAuthorization();

                app.MapControllers();

                app.Run();
                """),
            ("Types.cs", """
                namespace MultiShop.Basket.LoginServices { public interface ILoginService { } public class LoginService : ILoginService { } }
                namespace MultiShop.Basket.Services { public interface IBasketService { } public class BasketService : IBasketService { } }
                namespace MultiShop.Basket.Settings
                {
                    public class RedisSettings
                    {
                        public string Host { get; set; } = "";
                        public int Port { get; set; }
                    }

                    public class RedisService
                    {
                        public RedisService(string host, int port) { }
                        public void Connect() { }
                    }
                }
                """)),
    ];

    /// <summary>MultiShop Order: an API over the service's Application and Persistence projects.</summary>
    public static FixtureProject[] MultiShopOrder =>
    [
        new("MultiShop.Order.Application", false, [],
            ("Services/ServiceRegistration.cs", """
                using Microsoft.Extensions.Configuration;
                using Microsoft.Extensions.DependencyInjection;

                namespace MultiShop.Order.Application.Services;

                public static class ServiceRegistration
                {
                    public static void AddApplicationServices(this IServiceCollection services, IConfiguration configuration)
                    {
                        services.AddMediatR(config => config.RegisterServicesFromAssembly(typeof(ServiceRegistration).Assembly));
                    }
                }
                """),
            ("Types.cs", """
                namespace MultiShop.Order.Application.Interfaces { public interface IRepository<T> where T : class { } }
                namespace MultiShop.Order.Application.Features.CQRS.Handlers.AddressHandlers
                {
                    public class GetAddressQueryHandler { }
                    public class GetAddressByIdQueryHandler { }
                    public class CreateAddressCommandHandler { }
                    public class UpdateAddressCommandHandler { }
                    public class RemoveAddressCommandHandler { }
                }
                namespace MultiShop.Order.Application.Features.CQRS.Handlers.OrderDetailHandlers
                {
                    public class GetOrderDetailQueryHandler { }
                    public class GetOrderDetailByIdQueryHandler { }
                    public class CreateOrderDetailCommandHandler { }
                    public class UpdateOrderDetailCommandHandler { }
                    public class RemoveOrderDetailCommandHandler { }
                }
                """)),
        new("MultiShop.Order.Persistence", false, ["MultiShop.Order.Application"], ("Types.cs", """
            namespace MultiShop.Order.Persistence.Context { public class OrderContext : Microsoft.EntityFrameworkCore.DbContext { } }
            namespace MultiShop.Order.Persistence.Repositories { public class Repository<T> : MultiShop.Order.Application.Interfaces.IRepository<T> where T : class { } }
            """)),
        // Another of the solution's programs: with the order API alone in view, the fix can tell
        // nothing about which projects are the service's own.
        new("MultiShop.Payment", true, [], ("Program.cs", """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            var app = builder.Build();
            app.MapControllers();
            app.Run();
            """)),
        new("MultiShop.Order.WebApi", true, ["MultiShop.Order.Application", "MultiShop.Order.Persistence"], ("Program.cs", """
            using Microsoft.AspNetCore.Authentication.JwtBearer;
            using MultiShop.Order.Application.Features.CQRS.Handlers.AddressHandlers;
            using MultiShop.Order.Application.Features.CQRS.Handlers.OrderDetailHandlers;
            using MultiShop.Order.Application.Interfaces;
            using MultiShop.Order.Application.Services;
            using MultiShop.Order.Persistence.Context;
            using MultiShop.Order.Persistence.Repositories;
            using Scalar.AspNetCore;

            var builder = WebApplication.CreateBuilder(args);

            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
            {
                options.Authority = builder.Configuration["IdentityServerUrl"];
                options.RequireHttpsMetadata = false;
                options.Audience = "ResourceOrder";
            });

            builder.Services.AddDbContext<OrderContext>();

            builder.Services.AddScoped(typeof(IRepository<>), typeof(Repository<>));
            builder.Services.AddApplicationServices(builder.Configuration);

            builder.Services.AddScoped<GetAddressQueryHandler>();
            builder.Services.AddScoped<GetAddressByIdQueryHandler>();
            builder.Services.AddScoped<CreateAddressCommandHandler>();
            builder.Services.AddScoped<UpdateAddressCommandHandler>();
            builder.Services.AddScoped<RemoveAddressCommandHandler>();

            builder.Services.AddScoped<GetOrderDetailQueryHandler>();
            builder.Services.AddScoped<GetOrderDetailByIdQueryHandler>();
            builder.Services.AddScoped<CreateOrderDetailCommandHandler>();
            builder.Services.AddScoped<UpdateOrderDetailCommandHandler>();
            builder.Services.AddScoped<RemoveOrderDetailCommandHandler>();

            builder.Services.AddOpenApi();
            builder.Services.AddControllers();

            var app = builder.Build();

            // Configure the HTTP request pipeline.
            if (app.Environment.IsDevelopment())
            {
                app.MapOpenApi();
                app.MapScalarApiReference();
            }

            app.UseHttpsRedirection();

            app.UseAuthentication();
            app.UseAuthorization();

            app.MapControllers();

            app.Run();
            """)),
    ];

    private static FixtureProject MsServiceDefaults => new("Microservices.ServiceDefaults", false, [], ("Extensions.cs", """
        namespace Microsoft.Extensions.Hosting;

        public static class Extensions
        {
            public static IHostApplicationBuilder AddServiceDefaults(this IHostApplicationBuilder builder) => builder;

            public static WebApplication MapDefaultEndpoints(this WebApplication app) => app;
        }
        """));

    /// <summary>
    /// .NET-Microservices-Sample Basket: the migration in one <c>if</c> with the pipeline's
    /// development middleware, and registrations that read a local copy of the configuration.
    /// </summary>
    public static FixtureProject[] MsSampleBasket =>
    [
        MsServiceDefaults,
        new("OrderService", true, ["Microservices.ServiceDefaults"], ("Program.cs", """
            var builder = WebApplication.CreateBuilder(args);
            builder.AddServiceDefaults();
            var app = builder.Build();
            app.MapDefaultEndpoints();
            app.Run();
            """)),
        new("BasketService", true, ["Microservices.ServiceDefaults"],
            ("Program.cs", """
                using BasketService.Infrastructure.Contexts;
                using BasketService.Infrastructure.MappingProfile;
                using BasketService.MessageBus.Config;
                using BasketService.MessageBus.ReceivedMessages.ProductMessages;
                using BasketService.MessageBus.SendMessages;
                using BasketService.Model.Services.BasketService;
                using BasketService.Model.Services.CacheService;
                using BasketService.Model.Services.DiscountService;
                using BasketService.Model.Services.ProductService;
                using Microsoft.AspNetCore.Authentication.JwtBearer;
                using Microsoft.AspNetCore.Builder;
                using Microsoft.AspNetCore.Http;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.Configuration;
                using Microsoft.Extensions.DependencyInjection;
                using Microsoft.Extensions.Hosting;
                using Microsoft.IdentityModel.Tokens;
                using Microsoft.OpenApi.Models;


                var builder = WebApplication.CreateBuilder(args);

                builder.AddServiceDefaults();

                IConfiguration configuration = builder.Configuration;

                builder.Services.AddControllers();
                builder.Services.AddSwaggerGen(c =>
                {
                    c.SwaggerDoc("v1", new OpenApiInfo { Title = "OrderService", Version = "v1" });
                });

                builder.Services.AddOutputCache();

                builder.Services.AddDbContext<BasketDataBaseContext>(o =>
                    o.UseSqlServer(configuration["BasketConnection"]), ServiceLifetime.Singleton);

                builder.Services.AddStackExchangeRedisCache(options =>
                {
                    options.Configuration = configuration["CacheSettings:ConnectionString"];
                });

                builder.Services.AddAutoMapper(typeof(BasketMappingProfile));
                builder.Services.Configure<RabbitMqConfiguration>(configuration.GetSection("RabbitMq"));

                builder.Services.AddTransient<IBasketService, BasketService.Model.Services.BasketService.BasketService>();
                builder.Services.AddTransient<IDiscountService, BasketService.Model.Services.DiscountService.DiscountService>();
                builder.Services.AddTransient<IProductService, ProductService>();
                builder.Services.AddTransient<ICacheService, CacheService>();

                builder.Services.AddHostedService<ReceivedUpdateProductNameMessage>();
                builder.Services.AddTransient<IMessageBus, RabbitMqMessageBus>();

                builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                    .AddJwtBearer(options =>
                    {
                        options.Authority = configuration["Identity:Uri"];
                        options.Audience = configuration["Identity:Audience"];
                        options.RequireHttpsMetadata = false;
                        options.TokenValidationParameters = new TokenValidationParameters()
                        {
                            ValidateIssuer = false
                        };
                    });


                var app = builder.Build();

                app.MapDefaultEndpoints();

                if (app.Environment.IsDevelopment() || app.Environment.IsProduction())
                {
                    app.UseDeveloperExceptionPage();
                    app.UseSwagger();
                    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "BasketService v1"));

                    using var scope = app.Services.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<BasketDataBaseContext>();
                    db.Database.Migrate();
                }

                app.UseHttpsRedirection();

                app.UseCookiePolicy(new CookiePolicyOptions { MinimumSameSitePolicy = SameSiteMode.Lax });

                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();

                app.MapDefaultControllerRoute();

                app.Run();
                """),
            ("Types.cs", """
                namespace BasketService.Infrastructure.Contexts { public class BasketDataBaseContext : Microsoft.EntityFrameworkCore.DbContext { } }
                namespace BasketService.Infrastructure.MappingProfile { public class BasketMappingProfile { } }
                namespace BasketService.MessageBus.Config { public class RabbitMqConfiguration { } }
                namespace BasketService.MessageBus.ReceivedMessages.ProductMessages { public class ReceivedUpdateProductNameMessage : Microsoft.Extensions.Hosting.BackgroundService { } }
                namespace BasketService.MessageBus.SendMessages { public interface IMessageBus { } public class RabbitMqMessageBus : IMessageBus { } }
                namespace BasketService.Model.Services.BasketService { public interface IBasketService { } public class BasketService : IBasketService { } }
                namespace BasketService.Model.Services.CacheService { public interface ICacheService { } public class CacheService : ICacheService { } }
                namespace BasketService.Model.Services.DiscountService { public interface IDiscountService { } public class DiscountService : IDiscountService { } }
                namespace BasketService.Model.Services.ProductService { public interface IProductService { } public class ProductService : IProductService { } }
                """)),
    ];

    /// <summary>
    /// .NET-Microservices-Sample Order: a factory over the local copy of the configuration, and
    /// authorization policies named from it.
    /// </summary>
    public static FixtureProject[] MsSampleOrder =>
    [
        MsServiceDefaults,
        new("BasketService", true, ["Microservices.ServiceDefaults"], ("Program.cs", """
            var builder = WebApplication.CreateBuilder(args);
            builder.AddServiceDefaults();
            var app = builder.Build();
            app.MapDefaultEndpoints();
            app.Run();
            """)),
        new("OrderService", true, ["Microservices.ServiceDefaults"],
            ("Program.cs", """
                using Microsoft.AspNetCore.Authentication.JwtBearer;
                using Microsoft.AspNetCore.Builder;
                using Microsoft.Extensions.Configuration;
                using Microsoft.Extensions.DependencyInjection;
                using Microsoft.Extensions.Hosting;
                using Microsoft.IdentityModel.Tokens;
                using Microsoft.OpenApi.Models;
                using OrderService.Infrastructure.Context;
                using OrderService.MessageBus.Base;
                using OrderService.MessageBus.RecievedMessage;
                using OrderService.MessageBus.RecievedMessage.ProductMessages;
                using OrderService.MessageBus.SendMessages;
                using OrderService.Model.Services.OrderService;
                using OrderService.Model.Services.ProductService;
                using OrderService.Model.Services.RegisterOrderService;
                using RestSharp;

                var builder = WebApplication.CreateBuilder(args);

                builder.AddServiceDefaults();

                IConfiguration configuration = builder.Configuration;

                builder.Services.AddControllers();
                builder.Services.AddSwaggerGen(c =>
                {
                    c.SwaggerDoc("v1", new OpenApiInfo { Title = "OrderService", Version = "v1" });
                });

                builder.Services.AddOutputCache();

                builder.Services.AddTransient<IOrderDataBaseContext, OrderDataBaseContext>();

                builder.Services.Configure<RabbitMqConfiguration>(configuration.GetSection("RabbitMq"));

                builder.Services.AddTransient<IOrderService, OrderService.Model.Services.OrderService.OrderService>();
                builder.Services.AddTransient<IRegisterOrderService, RegisterOrderService>();
                builder.Services.AddTransient<IProductService, ProductService>();
                builder.Services.AddTransient<IVerifyProductService>(p =>
                    new VerifyProductService(new RestClient(configuration["MicroServiceAddress:Product:Uri"])));

                builder.Services.AddHostedService<ReceivedOrderCreatedMessage>();
                builder.Services.AddHostedService<ReceivedPaymentOfOrderMessage>();
                builder.Services.AddHostedService<ReceivedUpdateProductNameMessage>();
                builder.Services.AddTransient<IMessageBus, RabbitMqMessageBus>();

                builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                    .AddJwtBearer(option =>
                    {
                        option.Authority = configuration["Identity:Uri"];
                        option.Audience = configuration["Identity:Audience"];
                        option.RequireHttpsMetadata = false;
                        option.TokenValidationParameters = new TokenValidationParameters()
                        {
                            ValidateIssuer = false
                        };
                    });

                builder.Services.AddAuthorization(option =>
                {
                    option.AddPolicy(configuration["Identity:Scopes:OrdersManagement"], policy =>
                    {
                        policy.RequireClaim("scope", $"{configuration["Identity:Audience"]}.{configuration["Identity:Scopes:OrdersManagement"]}");    });
                    option.AddPolicy(configuration["Identity:Scopes:GetOrders"], policy =>
                    {
                        policy.RequireClaim("scope",
                            $"{configuration["Identity:Audience"]}.{configuration["Identity:Scopes:GetOrders"]}");
                    });
                });

                var app = builder.Build();

                app.MapDefaultEndpoints();

                if (app.Environment.IsDevelopment() || app.Environment.IsProduction())
                {
                    app.UseDeveloperExceptionPage();
                    app.UseSwagger();
                    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "OrderService v1"));
                }

                app.UseHttpsRedirection();

                app.UseRouting();
                app.UseAuthentication();
                app.UseAuthorization();

                app.MapDefaultControllerRoute();

                app.Run();
                """),
            ("Types.cs", """
                namespace OrderService.Infrastructure.Context { public interface IOrderDataBaseContext { } public class OrderDataBaseContext : IOrderDataBaseContext { } }
                namespace OrderService.MessageBus.Base { public class RabbitMqConfiguration { } }
                namespace OrderService.MessageBus.RecievedMessage
                {
                    public class ReceivedOrderCreatedMessage : Microsoft.Extensions.Hosting.BackgroundService { }
                    public class ReceivedPaymentOfOrderMessage : Microsoft.Extensions.Hosting.BackgroundService { }
                }
                namespace OrderService.MessageBus.RecievedMessage.ProductMessages { public class ReceivedUpdateProductNameMessage : Microsoft.Extensions.Hosting.BackgroundService { } }
                namespace OrderService.MessageBus.SendMessages { public interface IMessageBus { } public class RabbitMqMessageBus : IMessageBus { } }
                namespace OrderService.Model.Services.OrderService { public interface IOrderService { } public class OrderService : IOrderService { } }
                namespace OrderService.Model.Services.ProductService
                {
                    public interface IProductService { } public class ProductService : IProductService { }
                    public interface IVerifyProductService { }
                    public class VerifyProductService : IVerifyProductService { public VerifyProductService(RestSharp.RestClient client) { } }
                }
                namespace OrderService.Model.Services.RegisterOrderService { public interface IRegisterOrderService { } public class RegisterOrderService : IRegisterOrderService { } }
                """)),
    ];
}
