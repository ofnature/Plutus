using Dalamud.Game.Addon.Lifecycle;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Plutus;

internal sealed class Service
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager         CommandManager  { get; private set; } = null!;
    [PluginService] internal static IClientState            ClientState     { get; private set; } = null!;
    [PluginService] internal static ICondition              Condition       { get; private set; } = null!;
    [PluginService] internal static IDataManager            DataManager     { get; private set; } = null!;
    [PluginService] internal static IFramework              Framework       { get; private set; } = null!;
    [PluginService] internal static IGameGui                GameGui         { get; private set; } = null!;
    [PluginService] internal static IObjectTable            ObjectTable     { get; private set; } = null!;
    [PluginService] internal static IPluginLog              Log             { get; private set; } = null!;
    [PluginService] internal static IChatGui                ChatGui         { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle         AddonLifecycle  { get; private set; } = null!;
    [PluginService] internal static IGameInventory          GameInventory   { get; private set; } = null!;
    [PluginService] internal static IMarketBoard            MarketBoard     { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider    GameInterop     { get; private set; } = null!;
    [PluginService] internal static IContextMenu            ContextMenu     { get; private set; } = null!;
    [PluginService] internal static ITextureProvider        Textures        { get; private set; } = null!;
}

/// <summary>
/// Dalamud 15.0.2+ addon lifecycle: register once, unregister by delegate only (copied from SealBreaker).
/// </summary>
internal sealed class AddonLifecycleRegistration : IDisposable
{
    private readonly List<IAddonLifecycle.AddonEventDelegate> _handlers = [];
    private bool _disposed;

    public void Register(AddonEvent eventType, string addonName, IAddonLifecycle.AddonEventDelegate handler)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Service.AddonLifecycle.RegisterListener(eventType, addonName, handler);
        if (!_handlers.Contains(handler))
            _handlers.Add(handler);
    }

    /// <summary>Listen to every addon (sniffer). Same unregister path.</summary>
    public void RegisterAll(AddonEvent eventType, IAddonLifecycle.AddonEventDelegate handler)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Service.AddonLifecycle.RegisterListener(eventType, handler);
        if (!_handlers.Contains(handler))
            _handlers.Add(handler);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        foreach (var handler in _handlers)
            Service.AddonLifecycle.UnregisterListener(handler);

        _handlers.Clear();
        _disposed = true;
    }
}
