using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Niobium.Platform;
using Niobium.Database.StorageTable;
using TableSettings = Niobium.Database.StorageTable.Constants;

namespace Niobium.Identity.API
{
    public static partial class DependencyModule
    {
        public static TBuilder AddCore<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
            => builder.AddCore(builder.Configuration.GetSection(nameof(IdentityAPIOptions)).Bind);

        private sealed class CoreRegistration { }

        public static TBuilder AddCore<TBuilder>(this TBuilder builder, Action<IdentityAPIOptions>? options) where TBuilder : IHostApplicationBuilder
        {
            if (!builder.Services.TryBeginModuleRegistration<CoreRegistration>())
                return builder;

            // The framework's builder overload enables interactive credentials in Development.
            // Use the service overload so the same worker configuration applies everywhere.
            IConfiguration configuration = builder.Configuration;
            Platform.StorageTable.DependencyModule.AddDatabase(builder.Services,
                configuration.GetSection(nameof(StorageTableOptions)).Bind);
            builder.Services.AddOptions<StorageTableOptions>()
                .PostConfigure(o => o.ReportSemanticFailures = true)
                .Validate(o => o.ReportSemanticFailures && !o.EnableInteractiveIdentity
                    && String.IsNullOrWhiteSpace(o.FullyQualifiedDomainName)
                    && ValidTableSettings(configuration), "Invalid Identity Table configuration.")
                .ValidateOnStart();
            Platform.Identity.DependencyModule.AddIdentity(builder);

            builder.Services.Configure<IdentityAPIOptions>(o => options?.Invoke(o));

            builder.Services.AddSingleton<ProfileServiceAuthorizor>();
            builder.Services.AddTransient<IAuthenticator, Authenticator>();
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<EmailRegistrationPolicy>();
            builder.Services.AddTransient<IEmailRegistration, EmailRegistration>();
            builder.Services.AddTransient<ILoginRequestHandler, EmailLoginRequestHandler>();
            builder.Services.AddTransient<ILoginRequestHandler, PasswordLoginRequestHandler>();
            builder.Services.AddDomain<AuthenticationDomain, User>();

            builder.Services.AddTransient<ProfileRepository>();
            builder.Services.AddTransient<IRepository<Dictionary<string, object>>>(sp => sp.GetRequiredService<ProfileRepository>());

            AddIdentityDiscoveryClient(builder.Services);

            return builder;
        }

        // Bicep supplies the data endpoint. Do not allow a stale higher-priority override
        // or accidentally enter the framework's delegated resource-token path.
        private static bool ValidTableSettings(IConfiguration configuration)
        {
            if (!Uri.TryCreate(configuration[TableSettings.DefaultTableServiceUriSetting], UriKind.Absolute, out Uri? uri)
                || !String.IsNullOrEmpty(uri.UserInfo) || !String.IsNullOrEmpty(uri.Query)
                || !String.IsNullOrEmpty(uri.Fragment))
                return false;

            string? client = configuration[TableSettings.ManagedIdentitySetting];
            if (uri.IsLoopback && String.IsNullOrEmpty(client))
                return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

            return uri.Scheme == Uri.UriSchemeHttps && uri.HostNameType == UriHostNameType.Dns
                && uri.AbsolutePath == "/" && Guid.TryParseExact(client, "D", out Guid id) && id != Guid.Empty;
        }
    }
}
