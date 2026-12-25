using UnityEngine;

namespace NarcoNet;

/// <summary>
///     The component BepInEx puts in the scene for NarcoNet. Passes Unity's callbacks to the plugin
///     and holds nothing itself, so everything the sync does stays in ordinary managed code.
/// </summary>
public sealed class NarcoBehaviour(IntPtr pointer) : MonoBehaviour(pointer)
{
    /// <summary>Set before the component is added, since IL2CPP gives its constructor no arguments.</summary>
    internal static NarcoPlugin? Plugin { get; set; }

    private void Start() => Plugin?.Start();

    private void Update() => Plugin?.Update();

    private void OnGUI() => Plugin?.OnGUI();
}
