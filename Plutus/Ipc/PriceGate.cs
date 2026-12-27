using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Plutus.Capture;
using Plutus.Market;

namespace Plutus.Ipc;

/// <summary>
/// <c>Plutus.GetPricesJson(uint[] itemIds) → Task&lt;string&gt;</c>: home-world prices for other plugins (Charon's retainer
/// gear list), so they need no Universalis client of their own. Call it on the framework thread (it reads the home
/// world); the task finishes on another one. It never fails: a problem comes back as <c>ok: false</c> with the reason.
/// The reply's shape is <see cref="PriceReply"/>.
/// </summary>
internal sealed class PriceGate : IDisposable
{
    public const string Gate = "Plutus.GetPricesJson";

    private readonly ICallGateProvider<uint[], Task<string>> _gate;

    public PriceGate(IDalamudPluginInterface pluginInterface)
    {
        _gate = pluginInterface.GetIpcProvider<uint[], Task<string>>(Gate);
        _gate.RegisterFunc(ids => Read(GameContext.HomeWorldName, ids));
    }

    private static async Task<string> Read(string world, uint[] ids)
    {
        var (items, status) = await UniversalisClient.FetchManyAsync(world, ids, listings: 100, entries: 0).ConfigureAwait(false);
        return PriceReply.Build(items, world, status, status.StartsWith("OK", StringComparison.Ordinal));
    }

    public void Dispose() => _gate.UnregisterFunc();
}
