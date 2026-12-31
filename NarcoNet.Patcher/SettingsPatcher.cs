using BepInEx;
using BepInEx.Preloader.Core.Patching;

using NarcoNet.Utilities;
using NarcoNet.Utilities.Settings;

namespace NarcoNet.Patcher;

/// <summary>Works before the plugins load, so that every mod starts with the server's values.</summary>
[PatcherPluginInfo(NarcoNetConstants.PluginGuid + ".patcher", "NarcoNet Patcher", NarcoNetVersion.Version)]
public sealed class SettingsPatcher : BasePatcher
{
    public override void Initialize() =>
        StartupSettings.Apply(Path.GetDirectoryName(Paths.BepInExRootPath)!, Environment.GetCommandLineArgs(), Log.LogWarning);
}
