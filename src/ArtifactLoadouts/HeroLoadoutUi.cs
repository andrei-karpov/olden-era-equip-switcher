extern alias Unity;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Hex.Session.HeroProfile;
using Hex.Session.UI.HeroProfile;
using Hex.UI;
using Unity::TMPro;
using Unity::UnityEngine;
using Unity::UnityEngine.Events;
using Unity::UnityEngine.EventSystems;
using Unity::UnityEngine.UI;

namespace ArtifactLoadoutPrototype;

// Clean UGUI controls: game objects supply artwork/font assets only.
internal sealed class HeroLoadoutUi
{
    private readonly Plugin _plugin;
    private GameObject? _root, _hint;
    private RectTransform? _host;
    private Canvas? _canvas;
    private IntPtr _window;
    private readonly Button?[] _buttons = new Button?[2];
    private readonly Image?[] _backgrounds = new Image?[2], _icons = new Image?[2], _selected = new Image?[2];
    private readonly Outline?[] _outlines = new Outline?[2];
    private readonly TextMeshProUGUI?[] _numbers = new TextMeshProUGUI?[2];
    private readonly UnityAction?[] _clicks = new UnityAction?[2];
    private readonly List<UnityAction<BaseEventData>> _pointerActions = new();
    private TextMeshProUGUI? _hintText;
    private int _hovered = -1;
    private bool _built;
    private float _lastStyleAttempt = -10;
    private string _stage = "not created", _placement = "not calculated";
    private NativeStyle _style = new(null, null, null, null);
    private static readonly Color Gold = new(0.94f, 0.76f, 0.36f, 1);
    // Shipped top side slots leave 31.5px above the central head slot.
    private const float Width = 36, Height = 28, Gap = 8, GroupWidth = Width * 2 + Gap;

    internal HeroLoadoutUi(Plugin plugin) => _plugin = plugin;
    internal bool IsCreatedFor(BhHeroProfileWindow window) => _built && _root != null && _window == window.Pointer;

    internal void Refresh(BhHeroProfileWindow window, Plugin.UiDescription state)
    {
        if (!_built || _root == null || _window != window.Pointer)
            if (!Build(window)) return;
        _root!.SetActive(true);
        _root.transform.SetAsLastSibling();
        Position(window);
        if ((_style.Armor == null || _style.Font == null) && Time.unscaledTime - _lastStyleAttempt > 1)
            UpdateStyle(window);
        for (int i = 0; i < 2; i++)
        {
            _buttons[i]!.interactable = state.CanSwitch;
            _selected[i]!.enabled = state.Active == i && _style.Selection != null;
            _outlines[i]!.enabled = state.Active == i && _style.Selection == null;
        }
        if (_hint != null && _hintText != null)
        {
            bool message = state.SwitchingTo is not null || state.Phase is "error" or "unavailable" or "rolled-back" or "pending";
            _hint.SetActive(message || _hovered >= 0);
            string hint = message ? state.Message : _hovered >= 0
                ? $"Набор {(_hovered == 0 ? "I" : "II")}{(state.Active == _hovered ? " (активен)" : "")}. Экипировка сохраняется автоматически." : "";
            _hintText.text = hint.Replace("\\r", " ").Replace("\\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        }
        _stage = "created";
    }

    internal void Hide()
    {
        _hovered = -1;
        if (_hint != null) _hint.SetActive(false);
        if (_root != null) _root.SetActive(false);
    }

    private bool Build(BhHeroProfileWindow window)
    {
        var host = window.gameObject.GetComponent(Il2CppType.Of<RectTransform>())?.Cast<RectTransform>();
        var canvas = window.gameObject.GetComponentInParent(Il2CppType.Of<Canvas>(), true)?.Cast<Canvas>();
        if (host == null || canvas == null)
            throw new InvalidOperationException("У формы героя отсутствует RectTransform или Canvas.");
        _host = host; _canvas = canvas;
        // Overlay Canvases have zero serialized dimensions before live layout.
        if (!Box(host.rect).CanContain(GroupWidth + 8, Height + 8))
        {
            Hide();
            _stage = "waiting for canvas layout";
            _plugin.TraceOnce("ui-waiting-layout", "CanvasHeroProfile has not received usable live dimensions");
            return false;
        }
        DisposeRoot();
        _host = host; _canvas = canvas; _window = window.Pointer;
        _root = NewRect("ArtifactPresetIcons_v0_6", host);
        _root.SetActive(false);
        _root.AddComponent(Il2CppType.Of<LayoutElement>()).Cast<LayoutElement>().ignoreLayout = true;
        var rect = Rect(_root);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(GroupWidth, Height);
        try
        {
            for (int i = 0; i < 2; i++)
            {
                int index = i;
                var go = NewRect("ArtifactPreset" + (i + 1), _root.transform);
                Place(go, i * (Width + Gap), 0, Width, Height);
                var image = go.AddComponent(Il2CppType.Of<Image>()).Cast<Image>();
                image.color = new Color(0.18f, 0.13f, 0.08f, 1);
                image.raycastTarget = true;
                image.alphaHitTestMinimumThreshold = 0;
                var button = go.AddComponent(Il2CppType.Of<Button>()).Cast<Button>();
                button.targetGraphic = image;
                button.navigation = new Navigation { mode = Navigation.Mode.None };
                button.transition = Selectable.Transition.ColorTint;
                var colors = ColorBlock.defaultColorBlock;
                colors.normalColor = Color.white;
                colors.highlightedColor = new Color(1.2f, 1.2f, 1.2f, 1);
                colors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1);
                colors.disabledColor = new Color(0.55f, 0.55f, 0.55f, 0.9f);
                button.colors = colors;
                button.onClick = new Button.ButtonClickedEvent();
                _clicks[i] = (Action)(() => _plugin.RunCommand(index == 0 ? "set1" : "set2"));
                button.onClick.AddListener(_clicks[i]);
                _buttons[i] = button; _backgrounds[i] = image;
                var outline = go.AddComponent(Il2CppType.Of<Outline>()).Cast<Outline>();
                outline.effectColor = Gold;
                outline.effectDistance = new Vector2(1.5f, -1.5f);
                _outlines[i] = outline;
                _selected[i] = ImageChild("SelectedFrame", go.transform, 0, 0, Width, Height);
                _selected[i]!.color = Gold;
                _selected[i]!.enabled = false;
                // Missing artwork/text must not roll back the two core controls.
                try
                {
                    _icons[i] = ImageChild("EquipmentSetIcon", go.transform, 6, 4, 18, 18);
                    _icons[i]!.enabled = false;
                    _numbers[i] = Label("PresetNumber", go.transform, 3, 1, 30, 26, 18);
                    _numbers[i]!.alignment = TextAlignmentOptions.Center;
                    _numbers[i]!.text = i == 0 ? "I" : "II";
                    var trigger = go.AddComponent(Il2CppType.Of<EventTrigger>()).Cast<EventTrigger>();
                    AddPointer(trigger, EventTriggerType.PointerEnter, () => _hovered = index);
                    AddPointer(trigger, EventTriggerType.PointerExit, () => { if (_hovered == index) _hovered = -1; });
                }
                catch (Exception ex) { _plugin.Trace("decoration-error", $"button={i + 1}; {ex}"); }
                go.SetActive(true);
                _plugin.Trace("button-created", $"number={i + 1}; backend=UnityEngine.UI.Button; active={go.activeSelf}; clickListener=true");
            }
            _built = true;
            _stage = "created";
            _root.SetActive(true);
            Position(window);
            _plugin.Trace("ui-created", "Two clean UGUI buttons attached to " + host.name);
            TryCreateHint();
            UpdateStyle(window);
            return true;
        }
        catch
        {
            DisposeRoot();
            _stage = "construction failed";
            throw;
        }
    }

    private void DisposeRoot()
    {
        if (_root != null) { _root.SetActive(false); Unity::UnityEngine.Object.Destroy(_root); }
        _root = null; _hint = null; _hintText = null; _built = false; _hovered = -1;
        Array.Clear(_buttons); Array.Clear(_backgrounds); Array.Clear(_icons);
        Array.Clear(_selected); Array.Clear(_outlines); Array.Clear(_numbers); Array.Clear(_clicks);
        _pointerActions.Clear();
    }

    private void AddPointer(EventTrigger trigger, EventTriggerType type, Action action)
    {
        UnityAction<BaseEventData> callback = (Action<BaseEventData>)(_ => action());
        _pointerActions.Add(callback);
        var entry = new EventTrigger.Entry { eventID = type, callback = new EventTrigger.TriggerEvent() };
        entry.callback.AddListener(callback);
        trigger.triggers.Add(entry);
    }

    private void TryCreateHint()
    {
        try
        {
            _hint = NewRect("PresetHint", _root!.transform);
            Place(_hint, (GroupWidth - 310) / 2, Height + 7, 310, 52);
            var background = _hint.AddComponent(Il2CppType.Of<Image>()).Cast<Image>();
            background.color = new Color(0.07f, 0.05f, 0.03f, 0.96f);
            background.raycastTarget = false;
            _hintText = Label("PresetHintText", _hint.transform, 8, 5, 294, 42, 14);
            _hintText.alignment = TextAlignmentOptions.Top;
            _hint.SetActive(false);
        }
        catch (Exception ex) { if (_hint != null) _hint.SetActive(false); _plugin.Trace("hint-error", ex.ToString()); }
    }

    private void UpdateStyle(BhHeroProfileWindow window)
    {
        _lastStyleAttempt = Time.unscaledTime;
        try
        {
            _style = FindStyle(window);
            for (int i = 0; i < 2; i++)
            {
                if (_style.Frame != null)
                {
                    _backgrounds[i]!.sprite = _style.Frame;
                    _backgrounds[i]!.type = Image.Type.Sliced;
                    _backgrounds[i]!.color = Color.white;
                }
                _selected[i]!.sprite = _style.Selection;
                _selected[i]!.type = Image.Type.Sliced;
                if (_icons[i] != null)
                {
                    _icons[i]!.sprite = _style.Armor;
                    _icons[i]!.color = Gold;
                    _icons[i]!.preserveAspect = true;
                    _icons[i]!.enabled = _style.Armor != null;
                }
                if (_numbers[i] != null)
                {
                    if (_style.Font != null) _numbers[i]!.font = _style.Font;
                    bool glyph = _style.Armor != null;
                    Place(_numbers[i]!.gameObject, glyph ? 23 : 3, glyph ? 15 : 1, glyph ? 11 : 30, glyph ? 12 : 26);
                    _numbers[i]!.fontSize = glyph ? 12 : 18;
                    _numbers[i]!.alignment = glyph ? TextAlignmentOptions.BottomRight : TextAlignmentOptions.Center;
                }
            }
            if (_hintText != null && _style.Font != null) _hintText.font = _style.Font;
            _plugin.TraceOnce("ui-style-" + (_style.Armor != null) + "-" + (_style.Font != null),
                $"armor={_style.Armor?.name}; frame={_style.Frame?.name}; font={_style.Font?.name}; missing artwork keeps I/II controls visible");
        }
        catch (Exception ex) { _plugin.TraceOnce("style-error-" + ex.Message, ex.ToString()); }
    }

    private static NativeStyle FindStyle(BhHeroProfileWindow window)
    {
        BhGenericButton? donor = null;
        var buttons = window.gameObject.GetComponentsInChildren(Il2CppType.Of<BhGenericButton>(), true);
        for (int i = 0; i < buttons.Length; i++)
        {
            var candidate = buttons[i].Cast<BhGenericButton>();
            if (candidate.name == "GENERIC BUTTON") { donor = candidate; break; }
            if (donor == null && candidate.label != null) donor = candidate;
        }
        TMP_FontAsset? font = donor?.label?.font;
        if (font == null)
        {
            var texts = window.gameObject.GetComponentsInChildren(Il2CppType.Of<TextMeshProUGUI>(), true);
            for (int i = 0; i < texts.Length && font == null; i++) font = texts[i].Cast<TextMeshProUGUI>().font;
        }
        Sprite? armor = null;
        var filters = window.gameObject.GetComponentsInChildren(Il2CppType.Of<BhInventoryFilterToggle>(), true);
        for (int i = 0; i < filters.Length && armor == null; i++)
        {
            var filter = filters[i].Cast<BhInventoryFilterToggle>();
            if (filter.type == col.EType.ARMOR) armor = filter.imageNoClick?.sprite ?? filter.imageClick?.sprite;
        }
        return new(font, SpriteIn(donor?.itemActive), SpriteIn(donor?.itemHighlite), armor);
    }

    private static Sprite? SpriteIn(GameObject? go)
    {
        if (go == null) return null;
        var images = go.GetComponentsInChildren(Il2CppType.Of<Image>(), true);
        for (int i = 0; i < images.Length; i++)
        {
            var image = images[i].Cast<Image>();
            if (image.sprite != null && image.color.a > 0) return image.sprite;
        }
        return null;
    }

    private void Position(BhHeroProfileWindow window)
    {
        UiBox? left = null, right = null, equipment = null;
        var views = window.slotViews.views;
        if (views != null)
            for (int i = 0; i < views.Count; i++)
            {
                var slot = views[i];
                if (slot == null || !slot.gameObject.activeInHierarchy) continue;
                var rect = slot.gameObject.GetComponent(Il2CppType.Of<RectTransform>())?.Cast<RectTransform>();
                if (rect == null) continue;
                var box = LocalBounds(_host!, rect);
                if (!box.Valid) continue;
                equipment = equipment is UiBox all ? all.Union(box) : box;
                if (slot.type == col.EType.UNIQUE_SLOT) left = box;
                if (slot.type == col.EType.BACK) right = box;
            }
        var host = Box(_host!.rect);
        var position = UiPlacement.Choose(host, left, right, equipment, GroupWidth, Height);
        Rect(_root!).anchoredPosition3D = new Vector3(position.X - host.CenterX, position.Y - host.CenterY, 0);
        _placement = position.Source;
    }

    internal object Diagnostics()
    {
        var groups = new List<object>();
        if (_host != null)
        {
            var ancestors = _host.GetComponentsInParent(Il2CppType.Of<CanvasGroup>(), true);
            for (int i = 0; i < ancestors.Length; i++)
            {
                var group = ancestors[i].Cast<CanvasGroup>();
                groups.Add(new { name = group.name, alpha = group.alpha, interactable = group.interactable, blocksRaycasts = group.blocksRaycasts });
            }
        }
        var raycaster = _canvas?.GetComponent(Il2CppType.Of<GraphicRaycaster>())?.Cast<GraphicRaycaster>();
        return new
        {
            created = _built && _root != null, stage = _stage,
            activeSelf = _root != null && _root.activeSelf,
            activeInHierarchy = _root != null && _root.activeInHierarchy,
            parent = _host?.name, hostRect = _host != null ? Box(_host.rect) : (UiBox?)null,
            canvasEnabled = _canvas != null && _canvas.enabled,
            sortingOrder = _canvas?.sortingOrder,
            raycasterEnabled = raycaster != null && raycaster.enabled,
            eventSystemPresent = EventSystem.current != null,
            canvasGroups = groups, placement = _placement,
            screenWidth = Screen.width, screenHeight = Screen.height,
            armorSprite = _style.Armor?.name, font = _style.Font?.name,
            buttons = Enumerable.Range(0, 2).Select(i => new
            {
                number = i + 1, exists = _buttons[i] != null,
                activeInHierarchy = _buttons[i] != null && _buttons[i]!.gameObject.activeInHierarchy,
                interactable = _buttons[i] != null && _buttons[i]!.IsInteractable(),
                clickListenerBound = _clicks[i] != null,
                hostBounds = _buttons[i] != null && _host != null ? LocalBounds(_host, Rect(_buttons[i]!.gameObject)) : (UiBox?)null,
                screenBounds = _buttons[i] != null ? ScreenBounds(Rect(_buttons[i]!.gameObject)) : (UiBox?)null,
                culled = _backgrounds[i] != null && _backgrounds[i]!.canvasRenderer.cull,
                inheritedAlpha = _backgrounds[i] != null ? _backgrounds[i]!.canvasRenderer.GetInheritedAlpha() : 0,
                rendererDepth = _backgrounds[i] != null ? _backgrounds[i]!.canvasRenderer.absoluteDepth : -1
            }).ToArray()
        };
    }

    private UiBox ScreenBounds(RectTransform rect)
    {
        var corners = new Il2CppStructArray<Vector3>(4);
        rect.GetWorldCorners(corners);
        Camera? camera = _canvas == null || _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
        var points = Enumerable.Range(0, 4).Select(i => RectTransformUtility.WorldToScreenPoint(camera, corners[i])).ToArray();
        return new(points.Min(p => p.x), points.Min(p => p.y), points.Max(p => p.x), points.Max(p => p.y));
    }

    private static UiBox LocalBounds(RectTransform parent, RectTransform child)
    {
        var corners = new Il2CppStructArray<Vector3>(4);
        child.GetWorldCorners(corners);
        var points = Enumerable.Range(0, 4).Select(i => parent.InverseTransformPoint(corners[i])).ToArray();
        return new(points.Min(p => p.x), points.Min(p => p.y), points.Max(p => p.x), points.Max(p => p.y));
    }

    private static UiBox Box(Rect rect) => new(rect.xMin, rect.yMin, rect.xMax, rect.yMax);
    private static RectTransform Rect(GameObject go) => go.GetComponent(Il2CppType.Of<RectTransform>()).Cast<RectTransform>();
    private static GameObject NewRect(string name, Transform parent)
    {
        var go = new GameObject(name, new[] { Il2CppType.Of<RectTransform>() });
        go.layer = parent.gameObject.layer;
        go.transform.SetParent(parent, false);
        go.transform.localScale = Vector3.one;
        go.transform.localRotation = Quaternion.identity;
        go.transform.localPosition = Vector3.zero;
        return go;
    }
    private static void Place(GameObject go, float x, float y, float width, float height)
    {
        var rect = Rect(go);
        rect.anchorMin = rect.anchorMax = new Vector2(0, 1);
        rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition3D = new Vector3(x, -y, 0);
        rect.sizeDelta = new Vector2(width, height);
    }
    private static Image ImageChild(string name, Transform parent, float x, float y, float w, float h)
    {
        var go = NewRect(name, parent); Place(go, x, y, w, h);
        var image = go.AddComponent(Il2CppType.Of<Image>()).Cast<Image>();
        image.raycastTarget = false;
        return image;
    }
    private static TextMeshProUGUI Label(string name, Transform parent, float x, float y, float w, float h, float size)
    {
        var go = NewRect(name, parent); Place(go, x, y, w, h);
        var label = go.AddComponent(Il2CppType.Of<TextMeshProUGUI>()).Cast<TextMeshProUGUI>();
        label.color = Gold; label.fontSize = size; label.raycastTarget = false;
        label.richText = false;
        label.parseCtrlCharacters = false;
        return label;
    }
    private sealed record NativeStyle(TMP_FontAsset? Font, Sprite? Frame, Sprite? Selection, Sprite? Armor);
}
