using Empostor.Api.Commands;
using Empostor.Api.Events;
using Empostor.Api.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace EoUserBRPlugin;

public sealed class EoUserBRPluginStartup : IPluginStartup
{
    public void ConfigureHost(IHostBuilder host) { }

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ICommand, SiteCommand>();
        services.AddSingleton<IEventListener, SiteChatListener>();
        services.AddSingleton<IEventListener, RoomCodeListener>();
    }
}