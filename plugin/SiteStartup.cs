using Empostor.Api.Commands;
using Empostor.Api.Events;
using Empostor.Api.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EoUserBRPlugin;

public sealed class SiteStartup : IPluginStartup
{
    public void ConfigureHost(IHostBuilder host) { }

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<SiteCommand>();
        services.AddSingleton<ICommand>(sp => sp.GetRequiredService<SiteCommand>());
        services.AddSingleton<RoomCodeListener>();
        services.AddSingleton<IEventListener>(sp => sp.GetRequiredService<RoomCodeListener>());
        services.AddSingleton<SiteChatListener>();
        services.AddSingleton<IEventListener>(sp => sp.GetRequiredService<SiteChatListener>());
    }
}
