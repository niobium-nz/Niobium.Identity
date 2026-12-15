using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Niobium.Platform;
using Niobium.Platform.Identity;

namespace Niobium.Identity.API
{
    public static class DependencyModule
    {
        private static volatile bool loaded;

        public static TBuilder AddCore<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
            => builder.AddCore(builder.Configuration.GetSection(nameof(IdentityAPIOptions)).Bind);

        public static TBuilder AddCore<TBuilder>(this TBuilder builder, Action<IdentityAPIOptions>? options) where TBuilder : IHostApplicationBuilder
        {
            ProfileEnvironmentBoundary.RequireSameEnvironment(builder.Configuration);

            if (loaded)
            {
                return builder;
            }

            loaded = true;

            Platform.StorageTable.DependencyModule.AddDatabase(builder);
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

            IHttpClientBuilder httpClientBuilder = builder.Services.AddHttpClient(Constants.DefaultHttpClientName, httpClient =>
            {
                httpClient.BaseAddress = new Uri("https://login.microsoftonline.com/");
            }).ConfigureAutoRedirect(false);

            bool devMode = builder.Configuration.IsDevelopmentEnvironment();
            if (!devMode)
            {
                httpClientBuilder.AddStandardResilienceHandler();
            }

            return builder;
        }
    }
}
