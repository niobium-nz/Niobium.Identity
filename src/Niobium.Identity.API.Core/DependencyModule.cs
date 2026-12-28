using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Niobium.Platform;
using Niobium.Platform.Identity;

namespace Niobium.Identity.API
{
    public static partial class DependencyModule
    {
        public static TBuilder AddCore<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
            => builder.AddCore(builder.Configuration.GetSection(nameof(IdentityAPIOptions)).Bind);

        public static TBuilder AddCoreForAuthority<TBuilder>(this TBuilder builder, IdentityHostAuthority authority) where TBuilder : IHostApplicationBuilder
            => builder.AddCore(builder.Configuration.GetSection(nameof(IdentityAPIOptions)).Bind, authority);

        public static TBuilder AddCore<TBuilder>(this TBuilder builder, Action<IdentityAPIOptions>? options) where TBuilder : IHostApplicationBuilder
            => builder.AddCore(options, IdentityHostAuthority.Capture(builder.Configuration));

        private static TBuilder AddCore<TBuilder>(this TBuilder builder, Action<IdentityAPIOptions>? options, IdentityHostAuthority authority) where TBuilder : IHostApplicationBuilder
        {
            authority.RequireSame(builder.Configuration);
            if (builder.Services.Any(d => d.ServiceType == typeof(IdentityHostAuthority)))
            {
                authority.RequireRegistered(builder.Services);
                return builder;
            }
            builder.Services.AddSingleton(authority);
            builder.Services.AddSingleton(new EmailChallengeStoragePolicy(authority.Stage == "test"));

            Platform.StorageTable.DependencyModule.AddDatabase(builder);
            authority.BindStorageFactory(builder.Services);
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
    }
}
