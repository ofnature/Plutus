using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Windowing;

namespace Plutus.Windows;

/// <summary>
/// Plutus's palette, "Treasury" (chosen 2026-12-14 from a three-way mockup): a vault green-black ground and
/// <b>electrum</b> — the pale gold-silver alloy of the first coins — as the identity accent. Pale on purpose: the
/// suite's amber gold is Daedalus's (and Hephaestus's, Mercury's, Caduceus's), and a pale accent stays clear of
/// the status colours a market tool leans on (green OK, amber held, red undercut).
/// The vocabulary (BgDeep / BgPanel / BgRow, text ramp, status ramp, one accent) is the suite's, as in Demeter.
/// </summary>
internal static class PlutusTheme
{
    public static readonly Vector4 BgDeep = C(0x0F1512);
    public static readonly Vector4 BgPanel = C(0x151D19);
    public static readonly Vector4 BgRow = C(0x1C2621);
    public static readonly Vector4 TitleBg = C(0x0B100E);
    public static readonly Vector4 Border = C(0x2A3A32);
    public static readonly Vector4 Button = C(0x24312A);

    public static readonly Vector4 Accent = C(0xD8CB8A);
    public static readonly Vector4 AccentDim = C(0x8C8455);
    public static readonly Vector4 AccentWash = C(0xD8CB8A, 0.12f);

    public static readonly Vector4 TextPrimary = C(0xECEBDD);
    public static readonly Vector4 TextSecondary = C(0xA3AA98);
    public static readonly Vector4 TextDisabled = C(0x6B7366);

    public static readonly Vector4 StatusGreen = C(0x4FCB7A);
    public static readonly Vector4 StatusYellow = C(0xE0A84A);
    public static readonly Vector4 StatusRed = C(0xE5604F);

    private static Vector4 C(uint rgb, float a = 1f)
        => new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, a);

    private static Vector4 Scale(Vector4 c, float f)
        => new(Math.Clamp(c.X * f, 0f, 1f), Math.Clamp(c.Y * f, 0f, 1f), Math.Clamp(c.Z * f, 0f, 1f), c.W);

    /// <summary>Push the palette into ImGui's window / frame / button colours. Returns the count for
    /// <see cref="ImGui.PopStyleColor(int)"/>. Child windows are left clear, so a caller chooses which panes
    /// sit on <see cref="BgPanel"/>.</summary>
    public static int PushWindowColors()
    {
        var n = 0;
        void Push(ImGuiCol col, Vector4 v) { ImGui.PushStyleColor(col, v); n++; }
        Push(ImGuiCol.WindowBg, BgDeep);
        Push(ImGuiCol.ChildBg, default);
        Push(ImGuiCol.PopupBg, BgPanel);
        Push(ImGuiCol.Border, Border);
        Push(ImGuiCol.TitleBg, TitleBg);
        Push(ImGuiCol.TitleBgActive, TitleBg);
        Push(ImGuiCol.TitleBgCollapsed, TitleBg);
        Push(ImGuiCol.MenuBarBg, TitleBg);
        Push(ImGuiCol.Text, TextPrimary);
        Push(ImGuiCol.TextDisabled, TextDisabled);
        Push(ImGuiCol.FrameBg, BgRow);
        Push(ImGuiCol.FrameBgHovered, Scale(BgRow, 1.25f));
        Push(ImGuiCol.FrameBgActive, Scale(BgRow, 1.45f));
        Push(ImGuiCol.Button, Button);
        Push(ImGuiCol.ButtonHovered, Scale(Button, 1.25f));
        Push(ImGuiCol.ButtonActive, Scale(Button, 1.45f));
        Push(ImGuiCol.Header, AccentWash);
        Push(ImGuiCol.HeaderHovered, AccentWash with { W = 0.20f });
        Push(ImGuiCol.HeaderActive, AccentWash with { W = 0.28f });
        Push(ImGuiCol.Separator, Border);
        Push(ImGuiCol.CheckMark, Accent);
        Push(ImGuiCol.SliderGrab, Accent);
        Push(ImGuiCol.SliderGrabActive, AccentDim);
        Push(ImGuiCol.ScrollbarBg, default);
        Push(ImGuiCol.ScrollbarGrab, Border);
        Push(ImGuiCol.ScrollbarGrabHovered, Scale(Border, 1.3f));
        Push(ImGuiCol.ScrollbarGrabActive, AccentDim);
        Push(ImGuiCol.TableHeaderBg, BgRow);
        Push(ImGuiCol.TableRowBg, default);
        Push(ImGuiCol.TableRowBgAlt, BgRow with { W = 0.55f });
        Push(ImGuiCol.TableBorderLight, Border);
        Push(ImGuiCol.TableBorderStrong, Border);
        Push(ImGuiCol.ResizeGrip, Border);
        Push(ImGuiCol.ResizeGripHovered, AccentDim);
        Push(ImGuiCol.ResizeGripActive, Accent);
        Push(ImGuiCol.Tab, BgRow);
        Push(ImGuiCol.TabHovered, AccentWash with { W = 0.30f });
        Push(ImGuiCol.TabActive, AccentWash with { W = 0.22f });
        return n;
    }

    /// <summary>Icon-only button with a tooltip (FontAwesome: the game font has no such glyphs).</summary>
    public static bool IconButton(string id, FontAwesomeIcon icon, string tooltip)
    {
        var clicked = ImGuiComponents.IconButton(id, icon);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
        return clicked;
    }
}

/// <summary>Base for every Plutus window: the palette goes into ImGui's own colours around each draw.</summary>
internal abstract class PlutusWindow : Window
{
    private int _pushed;

    protected PlutusWindow(string name, ImGuiWindowFlags flags = ImGuiWindowFlags.None) : base(name, flags) { }

    public override void PreDraw() => _pushed = PlutusTheme.PushWindowColors();

    public override void PostDraw()
    {
        if (_pushed > 0)
            ImGui.PopStyleColor(_pushed);
        _pushed = 0;
    }
}
