using Empostor.Api.Plugins;
using Microsoft.Extensions.Logging;

namespace EoUserBRPlugin;

[EmpostorPlugin("br.eouser.eouserbr", "EoUser-BR", "EoUser", "1.1.0")]
public sealed class EoUserBRPlugin : PluginBase
{
    private readonly ILogger<EoUserBRPlugin> _logger;

    public EoUserBRPlugin(ILogger<EoUserBRPlugin> logger)
    {
        _logger = logger;
    }

    public override ValueTask EnableAsync()
    {
        _logger.LogInformation("[EoUser-BR] Plugin enabled. #site and personalized room-code listener registered.");
        return default;
    }

    public override ValueTask DisableAsync()
    {
        _logger.LogInformation("[EoUser-BR] Plugin disabled.");
        return default;
    }
}
