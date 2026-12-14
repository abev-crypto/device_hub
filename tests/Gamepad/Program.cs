using System.Text.Json;
using G600Studio;

static void Require(bool condition, string description)
{
    if (!condition) throw new Exception(description);
}

var legacy = JsonSerializer.Deserialize<GamepadProfile>(
    """{"Enabled":true,"Threshold":55,"Bindings":{"b0":{"Type":0,"Code":65,"Modifiers":0},"b4":{"Type":4,"Code":2,"Modifiers":0}}}""")!;
var a = new PadAction(PadActionType.Keyboard, (int)Keys.A);
var b = new PadAction(PadActionType.Keyboard, (int)Keys.B);
var ergo = new PadAction(PadActionType.ErgoLayer, 2);
Require(legacy.Valid() && legacy.Layers == null && legacy.Resolve(0, "b0") == a, "legacy maps load as L0");
Require(legacy.Resolve(0, "b4") == ergo && ergo.DeviceAction == new MapAction(MapOperation.Layer, 2), "preserve Ergo68 actions");

var hold = new PadAction(PadActionType.LayerHold, 1);
var toggle = new PadAction(PadActionType.LayerToggle, 2);
var disabled = new PadAction(PadActionType.Disabled, 0);
var profile = legacy with
{
    Bindings = new(legacy.Bindings) { ["b1"] = hold, ["b2"] = toggle, ["a0"] = a },
    Layers = new() { [1] = new() { ["b0"] = b, ["b4"] = disabled }, [2] = new() { ["b0"] = ergo } }
};
var saved = JsonSerializer.Deserialize<GamepadProfile>(JsonSerializer.Serialize(profile))!;
Require(saved.Valid() && saved.Resolve(1, "b0") == b && saved.Resolve(1, "b4") == disabled, "saved overrides");
Require(saved.Resolve(1, "b1") == hold && saved.Resolve(1, "a0") == a, "overlays inherit L0");
Require(!(hold with { Code = GamepadProfile.LayerCount }).Valid(), "reject invalid destination");

var mapper = new PadMapper();
PadControl[] controls = [new("b0", "A"), new("b1", "LB"), new("b2", "RB"), new("b4", "X"), new("a0", "Stick")];
var outputs = new List<(PadAction Action, bool Down)>();
void Change(int _, PadAction action, bool down) => outputs.Add((action, down));
void Sample(ulong buttons, double axis = 0) => mapper.Update(saved, controls, new(buttons, -1, [axis]), Change);
void Expect(params (PadAction Action, bool Down)[] expected)
{
    Require(outputs.SequenceEqual(expected), $"unexpected actions: {string.Join(", ", outputs)}");
    outputs.Clear();
}

Sample(3);
Require(mapper.ActiveLayer == 0, "held switches are ignored until released after connecting");
Sample(0);
Sample(3);
Require(mapper.ActiveLayer == 1, "hold switches before resolving a simultaneous new press");
Sample(1);
Require(mapper.ActiveLayer == 0, "hold release reverts layer");
Sample(0);
Expect((b, true), (b, false));

Sample(2 | 16);
Sample(0);
Expect(); // Disabled overrides never emit their base action.

Sample(4);
Sample(4);
Sample(0);
Require(mapper.ActiveLayer == 2, "toggle persists after release and does not repeat");
Sample(2);
Require(mapper.ActiveLayer == 1, "hold takes precedence over a toggled layer");
Sample(0);
Require(mapper.ActiveLayer == 2, "hold release restores toggled layer");
Sample(1);
Sample(5);
Require(mapper.ActiveLayer == 0, "same inherited toggle returns to base");
Sample(0);
Expect((ergo, true), (ergo, false));

Sample(2, .6);
Sample(2, .5);
Sample(2, .4);
Expect((a, true), (a, false)); // 55% activation with release hysteresis.
Sample(0);
Sample(4);
Sample(5);
mapper.Reset(Change);
Require(mapper.ActiveLayer == 0, "disconnect or exit resets toggle state");
Sample(5);
Expect((ergo, true), (ergo, false));

Console.WriteLine("Gamepad layer checks passed.");

mapper.Reset(Change);
void DesktopSample(ulong buttons) => mapper.Update(saved, controls, new(buttons, -1, [0]), Change, 1);
DesktopSample(0);
DesktopSample(1);
DesktopSample(0);
DesktopSample(4);
DesktopSample(0);
Require(mapper.ActiveLayer == 2, "temporary toggle over app layer");
DesktopSample(4);
DesktopSample(0);
Require(mapper.ActiveLayer == 1, "return to app layer");
Expect((b, true), (b, false));
var hub = new PadAction(PadActionType.HubKey, 12);
Require(hub.Valid() && hub.KeyboardKeys().Single() == (int)Keys.F24, "gamepad trigger emits matching F key");

var stroke = new GestureStroke(40);
stroke.Add(0, -12);
Require(stroke.Trigger == "タップ", "ignore jitter");
stroke.Add(0, -28);
stroke.Add(0, -60);
stroke.Add(21, 0);
stroke.Add(20, 0);
Require(stroke.Trigger == "↑→", "recognize a turn and collapse repeated directions");
stroke.Add(0, 80);
Require(!DesktopProfile.Triggers.Contains(stroke.Trigger), "ignore longer unrelated paths");

var shortcut = new DesktopMacro("次へ", "↑→", [new(new(PadActionType.Keyboard, (int)Keys.Tab, 1), 50), new(null, 200)]);
var app = DesktopProfile.Default with { Name = "Editor", Application = @"C:\Apps\Editor.exe", GestureKey = 13, Macros = [shortcut] };
var desktop = new DesktopProfiles(true, true, [DesktopProfile.Default, app]);
var copy = JsonSerializer.Deserialize<DesktopProfiles>(JsonSerializer.Serialize(desktop))!;
copy.Validate();
Require(copy.Resolve(@"c:\apps\editor.EXE", null)?.Macros[0].Steps[1].Milliseconds == 200, "case insensitive match after reload");
Require(copy.Resolve(@"D:\Editor.exe", null) == copy.Items[0] && copy.Resolve("", 1) == copy.Items[1], "default and pin");
Require((copy with { Enabled = false }).Resolve("", 1) == null, "disable clears pin");
foreach (var invalid in new[] {
    app with { Macros = [shortcut, shortcut] },
    app with { Macros = [shortcut with { Trigger = "F13" }] },
    app with { Macros = [shortcut with { Steps = [new(new(PadActionType.Keyboard, (int)Keys.F14), 50)] }] },
    app with { Macros = [shortcut with { Steps = [new(null, -1)] }] }
})
{
    try { invalid.Validate(); throw new Exception("invalid macro accepted"); }
    catch (InvalidDataException) { }
}
Console.WriteLine("Desktop profiles, macros and gestures passed.");
