using AppGroupCar.AutoMapper;
using AppGroupCar.AutoMapper.Bus;
using AppGroupCar.Data;
using AppGroupCar.Entities;
using AppGroupCar.Entities.Bus;
using AppGroupCar.Entities.Identity;
using AppGroupCar.Helpers;
using AppGroupCar.Hubs;
using AppGroupCar.Middleware;
using AppGroupCar.Repositories.Auth.RefreshTokensRepo;
using AppGroupCar.Repositories.Auth.UserRepo;
using AppGroupCar.Repositories.BaseRepo;
using AppGroupCar.Services.Auth.AuthServices;
using AppGroupCar.Services.Auth.EmailServices;
using AppGroupCar.Services.Auth.RoleServices;
using AppGroupCar.Services.Auth.TokenServices;
using AppGroupCar.Services.Auth.UserServices;
using AppGroupCar.Services.Bus.BusRoute;
using AppGroupCar.Services.Bus.BookingServices;
using AppGroupCar.Services.Bus.SeatHoldServices;
using AppGroupCar.Services.Market.BookingItemServices;
using AppGroupCar.Services.Market.BookingOfferServices;
using AppGroupCar.Services.Market.BookingServices;
using AppGroupCar.Services.Bus.CompanyServices;
using AppGroupCar.Services.Bus.CompanyVehicleServices;
using AppGroupCar.Services.Bus.CompanyDriverServices;
using AppGroupCar.Services.Bus.SeatLayoutServices;
using AppGroupCar.Services.Bus.SeatStatusHistoryServices;
using AppGroupCar.Services.Bus.ShowtimeSeatServices;
using AppGroupCar.Services.Bus.ShowtimeServices;
using AppGroupCar.Services.Bus.ScheduleTemplateServices;
using AppGroupCar.Services.Bus.UserCompanyServices;
using AppGroupCar.Services.Market.MarketDriverServices;
using AppGroupCar.Services.Market.RideRequestServices;
using AppGroupCar.Services.Market.SharedRideOfferDetailServices;
using AppGroupCar.Services.Market.ShipmentRequestServices;
using AppGroupCar.Services.Market.VehicleServices;
using AppGroupCar.Services.Mytoys.LocationServices;
using AppGroupCar.Services.Mytoys.Photo;
using Hangfire;
using Hangfire.SqlServer;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using System.Text;
using AppGroupCar.Services.Market.OfferRoutePointServices;
using AppGroupCar.Services.Market.OfferServices;
using AppGroupCar.Services.Market.OfferServices.OfferShipmentServices;
using AppGroupCar.Services.Market.ShipmentOfferServices;
using AppGroupCar.Services.Market.ShipmentServices;
using AppGroupCar.Services.Search;
using AppGroupCar.Services.Reviews;
using AppGroupCar.Services.RouteRules;
using AppGroupCar.Services.Statistics.AdminSystemStatistics;
using AppGroupCar.Services.Statistics.AdminCompanyStatistics;
using AppGroupCar.Services.Common.CacheServices;
using AppGroupCar.Services.Wallet;
using StackExchange.Redis;

namespace AppGroupCar
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;

            Log.Logger = new LoggerConfiguration()
                .WriteTo.Console()
                .CreateBootstrapLogger();
            try
            {
                Log.Information("Đang khởi động ứng dụng...");


                var builder = WebApplication.CreateBuilder(args);

                // add cors
                builder.Services.AddCors(options =>
                {
                    options.AddPolicy("AllowAll", policy =>
                    {
                        policy.SetIsOriginAllowed(origin => true)
                              .AllowAnyHeader()
                              .AllowAnyMethod()
                              .AllowCredentials();
                    });
                });

                // SignalR
                builder.Services.AddSignalR(options =>
                {
                    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
                    options.ClientTimeoutInterval = TimeSpan.FromSeconds(30);
                    options.HandshakeTimeout = TimeSpan.FromSeconds(15);
                    options.EnableDetailedErrors = true;
                });

                // thêm log
                builder.Host.UseSerilog((context, services, configuration) => configuration
                .ReadFrom.Configuration(context.Configuration)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext());

                // Add services to the container.

                // Redis & CacheService
                var redisConn = builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379,password=GroupCar@Redis2026,abortConnect=false";
                builder.Services.AddSingleton<IConnectionMultiplexer>(sp => ConnectionMultiplexer.Connect(redisConn));
                builder.Services.AddSingleton<ICacheService, CacheService>();
                builder.Services.AddSingleton<ISeatHoldService, RedisSeatHoldService>();
                builder.Services.AddHostedService<SeatHoldExpirationWorker>();

                builder.Services.AddControllers();
                builder.Services.AddEndpointsApiExplorer();
                builder.Services.AddSwaggerGen(c =>
                {
                    // add JWT auth to swagger
                    c.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                    {
                        Name = "Authorization",
                        Type = Microsoft.OpenApi.Models.SecuritySchemeType.Http,
                        Scheme = "bearer",
                        BearerFormat = "JWT",
                        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                        Description = "Enter 'Bearer' [space] and then your valid token in the text input below.\r\n\r\nExample: \"Bearer eyJhbGciOiJI...\""
                    });
                    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
                {
                    {
                        new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                        {
                            Reference = new Microsoft.OpenApi.Models.OpenApiReference { Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme, Id = "Bearer" }
                        },
                        new string[] {}
                    }
                });
                });

                //var connectionString =
                //    builder.Configuration.GetConnectionString("AzureConnection")
                //    ?? throw new InvalidOperationException("AzureConnection is missing");
                var connectionString =
                    builder.Configuration.GetConnectionString("DefaultConnection");

                builder.Services.AddDbContext<ApplicationDbContext>(options =>
                    options.UseSqlServer(
                        connectionString,
                        sql =>
                        {
                            sql.UseNetTopologySuite();
                            sql.EnableRetryOnFailure(
                                maxRetryCount: 5,
                                maxRetryDelay: TimeSpan.FromSeconds(10),
                                errorNumbersToAdd: null
                            );
                        }
                    )
                );

                builder.Services.AddIdentity<ApplicationUser, ApplicationRole>(options =>
                {
                    // Password
                    options.Password.RequiredLength = 6;
                    options.Password.RequireDigit = false;
                    options.Password.RequireLowercase = false;
                    options.Password.RequireUppercase = false;
                    options.Password.RequireNonAlphanumeric = false;

                    // Lockout
                    options.Lockout.MaxFailedAccessAttempts = 5;
                    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);

                    // User
                    options.User.RequireUniqueEmail = true;

                    // SignIn
                    options.SignIn.RequireConfirmedEmail = false;
                })
                .AddRoles<ApplicationRole>()
                .AddEntityFrameworkStores<ApplicationDbContext>()
                .AddDefaultTokenProviders();


                var jwtSettings = builder.Configuration.GetSection("Jwt");
                var key = Encoding.UTF8.GetBytes(jwtSettings["Key"]);

                builder.Services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                })
                .AddJwtBearer(options =>
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = false,
                        ValidateAudience = false,
                        ValidateLifetime = true,
                        ValidateIssuerSigningKey = true,
                        ValidIssuer = jwtSettings["Issuer"],
                        ValidAudience = jwtSettings["Audience"],
                        IssuerSigningKey = new SymmetricSecurityKey(key),
                        RoleClaimType = "Roles"
                    };

                    options.Events = new JwtBearerEvents
                    {
                        OnMessageReceived = context =>
                        {
                            var accessToken = context.Request.Query["access_token"];
                            var path = context.HttpContext.Request.Path;
                            if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                            {
                                context.Token = accessToken;
                            }
                            return Task.CompletedTask;
                        }
                    };
                })
                .AddGoogle(options =>
                {
                    options.ClientId = builder.Configuration["Google:ClientId"]!;
                    options.ClientSecret = builder.Configuration["Google:ClientSecret"]!;
                });

                // repositories
                builder.Services.AddScoped<IUserRepository, UserRepository>();
                builder.Services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
                builder.Services.AddScoped(typeof(IBaseRepository<>), typeof(BaseRepository<>));

                // services
                builder.Services.AddScoped<ITokenService, TokenService>();
                builder.Services.AddScoped<IUserService, UserService>();
                builder.Services.AddScoped<IAuthService, AuthService>();
                builder.Services.AddScoped<IRoleService, RoleService>();
                builder.Services.AddScoped<IRideRequestService, RideRequestService>();
                builder.Services.AddScoped<IShipmentRequestServices, ShipmentRequestServices>();
                builder.Services.AddScoped<LocationService>();
                builder.Services.AddScoped<IPhotoService, PhotoService>();
                builder.Services.AddScoped<ICompanyService, CompanyService>();
                builder.Services.AddScoped<IBusRouteService, BusRouteService>();
                builder.Services.AddScoped<IUCService, UCService>();
                builder.Services.AddScoped<ICompanyVehicleService, CompanyVehicleService>();
                builder.Services.AddScoped<ICompanyDriverService, CompanyDriverService>();
                builder.Services.AddScoped<ISeatLayoutService, SeatLayoutService>();
                builder.Services.AddScoped<IBusShowtimeService, BusShowtimeService>();
                builder.Services.AddScoped<IBusScheduleTemplateService, BusScheduleTemplateService>();
                builder.Services.AddScoped<IShowtimeSeatService, ShowtimeSeatService>();
                builder.Services.AddScoped<IBusBookingService, BusBookingService>();
                builder.Services.AddScoped<ISeatStatusHistoryService, SeatStatusHistoryService>();
                builder.Services.AddScoped<IMarketDriverService, MarketDriverService>();
                builder.Services.AddScoped<IVehicleService, VehicleService>();
                builder.Services.AddScoped<IEmailService, EmailService>();
                builder.Services.AddScoped<IOfferService, OfferService>();
                builder.Services.AddScoped<ISharedRideOfferDetailService, SharedRideOfferDetailService>();
                builder.Services.AddScoped<IBookingService, BookingService>();
                builder.Services.AddScoped<IBookingOfferService, BookingOfferService>();
                builder.Services.AddScoped<IBookingItemService, BookingItemService>();
                builder.Services.AddScoped<IOfferRoutePointService, OfferRoutePointService>();
                builder.Services.AddScoped<IOfferShipmentSerivce, OfferShipmentService>();
                builder.Services.AddScoped<IShipmentOfferService, ShipmentOfferService>();
                builder.Services.AddScoped<IShipmentService, ShipmentService>();
                builder.Services.AddScoped<ITripSearchService, TripSearchService>();
                builder.Services.AddScoped<IReviewService, ReviewService>();
                builder.Services.AddScoped<IRouteRulePolicy, RouteRulePolicy>();
                builder.Services.AddScoped<IRouteValidationService, RouteValidationService>();
                builder.Services.Configure<RouteRuleSettings>(builder.Configuration.GetSection("RouteRules"));
                builder.Services.Configure<PaymentSettings>(builder.Configuration.GetSection("PaymentSettings"));
                builder.Services.AddScoped<IWalletService, WalletService>();
                builder.Services.AddScoped<IEscrowService, EscrowService>();
                builder.Services.AddScoped<IWithdrawService, WithdrawService>();
                builder.Services.AddScoped<IPaymentOrchestratorService, PaymentOrchestratorService>();
                builder.Services.AddScoped<IAdminSystemStatisticService, AdminSystemStatisticService>();
                builder.Services.AddScoped<IAdminCompanyStatisticService, AdminCompanyStatisticService>();

                // Map section trong appsettings vào class CloudinarySettings
                builder.Services.Configure<CloudinarySettings>(builder.Configuration.GetSection("CloudinarySettings"));

                // authoriztion
                builder.Services.AddAuthorization();

                //Đăng ký AutoMapper
                builder.Services.AddAutoMapper(cfg => { },
                typeof(ShipmentRequestMapping).Assembly);
                builder.Services.AddAutoMapper(cfg => { }, typeof(CompanyMapping).Assembly);
                builder.Services.AddAutoMapper(cfg => { }, typeof(BusRouteMapping).Assembly);
                builder.Services.AddAutoMapper(cfg => { }, typeof(CompanyVehicleMapping).Assembly);
                builder.Services.AddAutoMapper(cfg => { }, typeof(VehicleSeatLayoutMapping).Assembly);
                builder.Services.AddAutoMapper(cfg => { }, typeof(BusShowtimeMapping).Assembly);
                builder.Services.AddAutoMapper(cfg => { }, typeof(BusBookingMapping).Assembly);
                builder.Services.AddAutoMapper(cfg => { }, typeof(SeatStatusHistoryMapping).Assembly);

                // Cấu hình Hangfire lưu trữ bền vững trên SQL Server
                builder.Services.AddHangfire(config => config
                    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
                    .UseSimpleAssemblyNameTypeSerializer()
                    .UseRecommendedSerializerSettings()
                    .UseSqlServerStorage(connectionString, new SqlServerStorageOptions
                    {
                        CommandBatchMaxTimeout = TimeSpan.FromMinutes(5),
                        SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5),
                        QueuePollInterval = TimeSpan.FromSeconds(15),
                        UseRecommendedIsolationLevel = true,
                        DisableGlobalLocks = true,
                        PrepareSchemaIfNecessary = true
                    }));

                //Thêm Hangfire Server (Worker chạy ngầm)
                builder.Services.AddHangfireServer();

                var app = builder.Build();

                //khởi tạo role mỗi khi chạy lần đầu
                using (var scope = app.Services.CreateScope())
                {
                    var services = scope.ServiceProvider;
                    try
                    {
                        // Lấy các Manager từ hệ thống DI
                        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
                        var roleManager = services.GetRequiredService<RoleManager<ApplicationRole>>();

                        // Chạy hàm Seed
                        await IdentityDataInitializer.SeedDataAsync(userManager, roleManager);
                    }
                    catch (Exception ex)
                    {
                        var logger = services.GetRequiredService<ILogger<Program>>();
                        logger.LogError(ex, "Đã xảy ra lỗi khi Seed dữ liệu.");
                    }
                }

                // Kích hoạt giao diện quản lý Job của Hangfire
                app.UseHangfireDashboard("/hangfire"); // Truy cập http://localhost:port/hangfire để xem

                // Gỡ bỏ Hangfire job giữ chỗ cũ và dọn sạch dữ liệu Holding legacy tồn đọng trong DB (nếu có)
                using (var scope = app.Services.CreateScope())
                {
                    var services = scope.ServiceProvider;
                    try
                    {
                        var recurringJobManager = services.GetRequiredService<IRecurringJobManager>();
                        recurringJobManager.RemoveIfExists("release-expired-bus-bookings");

                        var vnTimeZone = TimeZoneInfo.FindSystemTimeZoneById(
                            OperatingSystem.IsWindows() ? "SE Asia Standard Time" : "Asia/Ho_Chi_Minh");

                        recurringJobManager.AddOrUpdate<IBusScheduleTemplateService>(
                            "generate-recurring-bus-showtimes",
                            service => service.GenerateAllActiveTemplatesAsync(),
                            "5 0 * * *",
                            new RecurringJobOptions { TimeZone = vnTimeZone });

                        var dbContext = services.GetRequiredService<ApplicationDbContext>();
                        var nowUtc = DateTime.UtcNow;

                        var legacyHeldSeats = await dbContext.Seats
                            .Where(s => s.Status == SeatStatus.Holding)
                            .ToListAsync();
                        foreach (var seat in legacyHeldSeats)
                        {
                            seat.Status = SeatStatus.Available;
                            seat.LastUpdatedAt = nowUtc;
                            seat.LastUpdateAt = nowUtc;
                        }

                        var legacyHeldBookings = await dbContext.BusBookings
                            .Where(b => b.Status == BusBookingStatus.Holding)
                            .ToListAsync();
                        foreach (var booking in legacyHeldBookings)
                        {
                            booking.Status = BusBookingStatus.Cancelled;
                            booking.ExpireAt = null;
                            booking.LastUpdateAt = nowUtc;
                        }

                        if (legacyHeldSeats.Count > 0 || legacyHeldBookings.Count > 0)
                        {
                            await dbContext.SaveChangesAsync();
                            var logger = services.GetRequiredService<ILogger<Program>>();
                            logger.LogInformation(
                                "Đã dọn dẹp dữ liệu giữ chỗ legacy trong DB: {SeatCount} ghế về Available, {BookingCount} đơn về Cancelled.",
                                legacyHeldSeats.Count,
                                legacyHeldBookings.Count);
                        }
                    }
                    catch (Exception ex)
                    {
                        var logger = services.GetRequiredService<ILogger<Program>>();
                        logger.LogWarning(ex, "Không thể dọn dẹp dữ liệu giữ chỗ legacy khi khởi động.");
                    }
                }

                app.UseSerilogRequestLogging();

                app.UseSwagger();
                app.UseSwaggerUI();
                app.UseHttpsRedirection();

                // add exception middleware
                app.UseMiddleware<ExceptionMiddleware>();

                app.UseRouting();
                // 2. KÍCH HOẠT CORS: Bắt buộc phải nằm GIỮA UseRouting và UseAuthentication/UseAuthorization
                app.UseCors("AllowAll");

                app.UseAuthentication();
                app.UseAuthorization();


                app.MapControllers();
                app.MapHub<SeatHub>("/hubs/seat");
                app.MapHub<PaymentHub>("/hubs/payment");

                app.Run();

            }
            catch (Exception ex) when (ex.GetType().Name != "HostAbortedException")
            {
                // Bắt mọi lỗi xảy ra làm sập app lúc mới chạy
                Log.Fatal(ex, "Ứng dụng chết ngắc ngay lúc khởi động!");
            }
        }
    }
    public static class IdentityDataInitializer
    {
        public static async Task SeedDataAsync(UserManager<ApplicationUser> userManager, RoleManager<ApplicationRole> roleManager)
        {
            // 1. Khởi tạo Roles
            string[] roleNames = { "Admin", "User", "Driver", "Company", "ADMIN_COMPANY", "STAFF_COMPANY" };
            foreach (var roleName in roleNames)
            {
                if (!await roleManager.RoleExistsAsync(roleName))
                {
                    await roleManager.CreateAsync(new ApplicationRole(roleName));
                }
            }

            // 2. Khởi tạo tài khoản Admin mặc định
            var adminEmail = "admin@example.com";
            var adminUser = await userManager.FindByEmailAsync(adminEmail);

            if (adminUser == null)
            {
                var newAdmin = new ApplicationUser
                {
                    UserName = "admin",
                    Email = adminEmail,
                    EmailConfirmed = true,
                    FullName = "System Administrator" // Trường custom nếu bạn có
                };

                // Tạo User với mật khẩu mặc định
                var result = await userManager.CreateAsync(newAdmin, "Admin@123");

                if (result.Succeeded)
                {
                    // Gán quyền Admin cho tài khoản vừa tạo
                    await userManager.AddToRoleAsync(newAdmin, "Admin");
                }
            }
        }
    }
}
