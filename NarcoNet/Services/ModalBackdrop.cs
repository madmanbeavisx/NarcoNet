using NarcoNet.UI;
using UnityEngine;
using UnityEngine.UI;

namespace NarcoNet.Services;

/// <summary>
///     A full-screen layer above every game canvas, shown while a NarcoNet window wants the player's
///     attention. It dims the game and swallows the clicks meant for it, so nobody starts a raid
///     behind an update that is still downloading.
///
///     This used to be done by deactivating the game's own UI roots, which they do not survive.
///     PreloaderUI's NotifierView unsubscribes from the notification manager in OnDisable, and only
///     the game's login subscribes it again. Once hidden and shown, it stayed deaf for the rest of
///     the session: no in-raid notifications and no sound. The next time the game registered a
///     profile-change handler, it dereferenced the manager the notifier had dropped. Thrown from the
///     post-raid flow, that stopped the statistics screen from ever opening.
///
///     So nothing of the game's is touched here. NarcoNet adds a layer of its own and takes it away.
/// </summary>
internal sealed class ModalBackdrop
{
    /// <summary>
    ///     The highest order a canvas can have, so the layer wins every raycast. NarcoNet's windows
    ///     are IMGUI, which draws after all canvases, so they still land on top of it.
    /// </summary>
    private const int SortingOrder = short.MaxValue;

    private GameObject? _root;

    public void SetVisible(bool visible)
    {
        if (visible)
        {
            // Unity's == also catches an object the engine destroyed behind our back.
            if (_root == null)
            {
                _root = Create();
            }

            if (!_root.activeSelf)
            {
                _root.SetActive(true);
            }
        }
        else if (_root != null && _root.activeSelf)
        {
            _root.SetActive(false);
        }
    }

    private static GameObject Create()
    {
        var root = new GameObject("NarcoNet Modal Backdrop");
        UnityEngine.Object.DontDestroyOnLoad(root);

        Canvas canvas = root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = SortingOrder;
        root.AddComponent<GraphicRaycaster>();

        var layer = new GameObject("Layer", typeof(RectTransform));
        layer.transform.SetParent(root.transform, false);

        var rect = (RectTransform)layer.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;

        // A raycast target with no handler: the click stops here and reaches nothing.
        Image image = layer.AddComponent<Image>();
        image.color = Colors.Overlay;
        image.raycastTarget = true;

        return root;
    }
}
