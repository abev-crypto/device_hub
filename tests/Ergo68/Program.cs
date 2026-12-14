using System.Buffers.Binary;
using System.Text.Json;
using G600Studio;

static void Require(bool condition, string reason)
{
    if (!condition) throw new Exception(reason);
}

static void CheckLayerPalette()
{
    string[] commands = ["MO", "TG", "TO", "OSL", "DF", "TT"];
    foreach (var (via, vial, bases, toCount) in new (int, int?, int[], int)[]
    {
        (9, null, [0x5100, 0x5300, 0x5010, 0x5400, 0x5200, 0x5800], 16),
        (10, null, [0x5100, 0x5300, 0x5000, 0x5400, 0x5200, 0x5800], 32),
        (13, null, [0x5220, 0x5260, 0x5200, 0x5280, 0x5240, 0x52c0], 32),
        (9, 6, [0x5220, 0x5260, 0x5200, 0x5280, 0x5240, 0x52c0], 32)
    })
    {
        var catalog = new ErgoKeycodes(via, 32, vial);
        var layerRows = catalog.PaletteChoices().Where(choice => choice.Group == "レイヤー").ToArray();
        Require(layerRows.Select(choice => choice.Label).SequenceEqual(new[] { "透過", "無効" }.Concat(commands)),
            "palette contains one row per layer command in the original order");
        for (int i = 0; i < commands.Length; i++)
        {
            int count = commands[i] == "TO" ? toCount : 32;
            Require(layerRows[i + 2].LayerCommand == new LayerKeyCommand(commands[i], bases[i], count),
                "each grouped layer command exposes the correct protocol-specific base and target count");
            for (int layer = 0; layer < count; layer++)
            {
                int code = bases[i] + layer;
                Require(catalog.TryGetLayerCommand(code, out var grouped, out int target) &&
                    ReferenceEquals(grouped, layerRows[i + 2]) && target == layer && catalog.Name(code) == $"{commands[i]}({layer})",
                    "all concrete keycodes resolve to their grouped row and retain their assigned-key label");
            }
        }
        Require(!catalog.TryGetLayerCommand(1, out _, out _) && !catalog.TryGetLayerCommand(0x5020, out _, out _),
            "transparency and unrecognized layer codes do not select a command");
    }
    Console.WriteLine("Passed: grouped layer palette, protocol-specific keycodes, legacy TO limit and assigned-key labels.");
}

var keys = ErgoLayout.Keys;
Require(keys.Length == 68 && keys.Select(k => k.Cell).Distinct().Count() == 68, "physical keys");
ushort[][] dragMap = [[0x431d, 0x0001, 0x00d1], [0x0000, 0x7e0a, 0xf123]];
var sourceSlot = new KeyMapSlot(0, 0);
Require(sourceSlot.TransferTo(dragMap, new(0, 1), copy: false) &&
    dragMap[0].SequenceEqual(new ushort[] { 0x0001, 0x431d, 0x00d1 }), "swapping whole tap/hold assignments");
Require(new KeyMapSlot(1, 2).TransferTo(dragMap, new(0, 1), copy: false) &&
    dragMap[1][2] == 0x431d && dragMap[0][1] == 0xf123, "cross-layer swapping unknown keycodes");
Require(new KeyMapSlot(1, 1).TransferTo(dragMap, sourceSlot, copy: true) &&
    dragMap[1][1] == 0x7e0a && dragMap[0][0] == 0x7e0a, "copying device-specific actions across layers");
Require(!sourceSlot.TransferTo(dragMap, sourceSlot, copy: false), "dropping onto yourself does not edit the map");
Console.WriteLine("Passed: same-layer swap, cross-layer swap, copy and same-slot drop.");
TapDanceKeymapChecks.Run();
CheckLayerPalette();
Require(keys[6].Row == 5 && keys[6].Column == 5 && keys[11].Cell == 35, "right-hand mirror");
foreach (var version in new[] { 9, 10, 11, 12, 13 })
{
    var hid = new SimulatedHid(version);
    using var device = new ErgoDevice(hid, "simulated");
    var map = await device.ReadMap();
    Require(map.Protocol == version && map.Layers.Length == 3, "identify");
    for (int layer = 0; layer < 3; layer++)
    for (int index = 0; index < keys.Length; index++)
        Require(map.Layers[layer][index] == hid.At(layer, keys[index].Row, keys[index].Column), "matrix read");
    var catalog = new ErgoKeycodes(version, 3);
    Require(catalog.Name(version < 11 ? 0x5101 : 0x5221) == "MO(1)", "versioned layer codes");
    Require(catalog.Name(0x0106) == "Ctrl+C" && catalog.Name(0x412c).Contains("L1"), "tap and shortcut");

    var edited = map.Layers.Select(row => row.ToArray()).ToArray();
    edited[0][0] = 0x0106;
    edited[2][11] = 0xabcd;
    hid.FailWriteResponseAt = 2; // EEPROM write succeeds, but its acknowledgement is lost.
    try { await device.SaveChanges(map, edited); throw new Exception("missing failure"); }
    catch (IOException) { }
    Require(map.Layers[0][0] == 0x0106 && map.Layers[2][11] != 0xabcd, "partial retry state");
    await device.SaveChanges(map, edited);
    Require(hid.Writes == 2 && hid.At(2, 5, 0) == 0xabcd && map.Layers[2][11] == 0xabcd, "only intended keys written");
    await device.SaveChanges(map, edited);
    Require(hid.Writes == 2, "no unnecessary writes");
    hid.Set(2, 5, 0, 0x1111);
    edited[2][11] = 0x2222;
    try { await device.SaveChanges(map, edited); throw new Exception("undetected external change"); }
    catch (IOException) { }
    Require(hid.At(2, 5, 0) == 0x1111 && hid.Writes == 2, "external edit preserved");
}
if (OperatingSystem.IsWindows())
{
    await TapDanceKeymapChecks.SaveAndReload();
    var simulated = new SimulatedVial(6);
    using var device = new ErgoDevice(simulated, "trackball", KeyboardModel.Trackball61);
    var map = await device.ReadMap();
    Require(map.Vial is { Protocol: 6, Uid: 0x1234, Options: 1 } && map.Protocol == 9, "Vial and VIA versions");
    Require(map.Layout is { Rows: 2, Columns: 3 } &&
        map.Layout.Keys.Select(k => (k.Row, k.Column)).SequenceEqual(new (byte, byte)[] { (0, 0), (1, 2), (0, 2) }),
        "active Vial layout option, decal omitted");
    Require(map.Layout.Keys[1].Width == 1.5f && map.Layout.Keys[2] is { X: 1, Y: 0, Rotation: 15 },
        "Vial key geometry");
    Require(map.Layers[1].SequenceEqual(new ushort[] { 0x0100, 0x0105, 0x0102 }), "Vial matrix offsets");
    var catalog = new ErgoKeycodes(map.Protocol, map.Layers.Length, map.Vial!.Protocol, map.Layout.CustomKeys);
    Require(catalog.Name(0x7e00) == "Scroll" && catalog.Name(0x5221) == "MO(1)" && catalog.Name(0x00d1) == "左クリック",
        "Vial 6 trackball, layer and mouse codes");
    Require(catalog.Legend(0x5221) == "Hold\nL1" && catalog.Legend(0x412c) == "Space\nHold L1" &&
        catalog.Legend(0x002a) == "Back\nspace", "key legends spell out the tap and hold actions");
    var edited = map.Layers.Select(row => row.ToArray()).ToArray();
    edited[1][2] = 0x7e00;
    simulated.Options = 0;
    try { await device.SaveChanges(map, edited); throw new Exception("accepted changed Vial layout"); }
    catch (IOException) { }
    Require(simulated.Writes == 0, "changed Vial layout blocked before write");
    simulated.Options = 1;
    await device.SaveChanges(map, edited);
    var reloaded = await device.ReadMap();
    Require(reloaded.Layers[1][2] == 0x7e00 && reloaded.Layers[1][1] == 0x0105 && simulated.Writes == 1,
        "Vial sparse update and readback");
    Console.WriteLine("Passed: Vial XZ layout, active layout options, custom keycodes, sparse save and readback.");

    var loadedDances = map.TapDances!;
    Require(loadedDances is [_, { Tap: 0x0104, Hold: 0x5221, DoubleTap: 0x0029, TapHold: 0x00d1, TappingTerm: 275 }] &&
        catalog.Name(0x5701) == "0x5701" && catalog.Name(0x5702) == "0x5702", "tap dance wire data stays available as raw codes and little-endian fields");
    var dances = loadedDances.ToArray();
    dances[0] = new(0x002c, 0x00e1, 0x0106, 0x5221, 340);
    dances[1] = dances[1] with { TappingTerm = 250 };
    edited[0][0] = 0x5700;
    simulated.LoseTapDanceReplyAt = 2;
    try { await device.SaveChanges(map, edited, dances); throw new Exception("missing tap dance save failure"); }
    catch (IOException) { }
    Require(loadedDances[0] == dances[0] && loadedDances[1] != dances[1] && simulated.Writes == 1,
        "verified tap dance edits advance baseline and key assignments await slot definitions");
    await device.SaveChanges(map, edited, dances);
    reloaded = await device.ReadMap();
    Require(reloaded.Layers[0][0] == 0x5700 && reloaded.TapDances!.SequenceEqual(dances) && simulated.TapDanceWrites == 2,
        "tap dance definitions save with their assignments and retry skips acknowledged and already written slots");
    dances[0] = dances[0] with { TappingTerm = 500 };
    simulated.TapDanceData[0][8] = 0xff;
    try { await device.SaveChanges(map, edited, dances); throw new Exception("overwrote external tap dance edit"); }
    catch (IOException) { }
    Require(simulated.TapDanceWrites == 2, "externally edited tap dance slot is preserved");
    var danceBackup = new VialBackup("414D:414E", 2, map.Protocol, map.Vial, edited, dances);
    Require(JsonSerializer.Deserialize<VialBackup>(JsonSerializer.Serialize(danceBackup))!.TapDances!.SequenceEqual(dances),
        "tap dance definitions survive a keymap backup");
    using var olderVial = new ErgoDevice(new SimulatedVial(3), "older-vial", KeyboardModel.Trackball61);
    using var disabledTapDance = new ErgoDevice(new SimulatedVial(6) { TapDanceData = [] }, "no-td", KeyboardModel.Trackball61);
    Require((await olderVial.ReadMap()).TapDances == null && (await disabledTapDance.ReadMap()).TapDances is [],
        "legacy Vial and firmware with no slots still load the basic keyboard editor");
    Console.WriteLine("Passed: Vial tap dance capabilities, save, lost acknowledgement, conflict detection and backup.");

    using var definitionJson = JsonDocument.Parse("""
        {"lighting":"vialrgb","matrix":{"rows":1,"cols":1},"layouts":{"keymap":[["0,0"]]},
        "customKeycodes":[{"name":"Auto-mode TG","shortName":"ATG","title":"Auto-mode Toggle"}]}
        """);
    var definition = new VialDefinition(definitionJson.RootElement, 6);
    var autoKey = definition.CreateLayout(0).CustomKeys.Single();
    Require(definition.HasRgb && autoKey.Group == VialDefinition.AutoMouseGroup && autoKey.Display.Contains("ATG"),
        "Vial definition supplies Auto Mouse actions and RGB capability");

    Require(map.HasVialRgb && map.HasTrackballSettings && !map.HasTrackballMotion, "older firmware keeps its existing capabilities");
    var rgbMap = map;
    var baseline = await device.ReadRgb(rgbMap);
    Require(baseline.Effects.SequenceEqual(new ushort[] { 0, 1, 2, 6, 14 }) &&
        baseline is { Settings: { Effect: 14, Speed: 32, Brightness: 64 }, MaxBrightness: 128 }, "VialRGB mode and effects");
    var editedRgb = new VialRgbSettings(2, 55, 170, 100, 96);
    simulated.LoseRgbSaveReply = true;
    try { await device.SaveRgb(rgbMap, baseline, editedRgb); throw new Exception("missing RGB save failure"); }
    catch (IOException) { }
    await device.SaveRgb(rgbMap, baseline, editedRgb);
    Require(simulated.RgbWrites == 1 && simulated.RgbSaves == 2 && simulated.PersistedRgb == editedRgb, "RGB save and retry");
    simulated.Rgb = editedRgb with { Brightness = 50 };
    try { await device.SaveRgb(rgbMap, baseline, editedRgb); throw new Exception("overwrote external LED edit"); }
    catch (IOException) { }
    try { await device.SaveRgb(rgbMap, baseline, editedRgb with { Effect = 1 }); throw new Exception("enabled external control"); }
    catch (InvalidDataException) { }
    Require(simulated.RgbWrites == 1 && simulated.RgbSaves == 2, "invalid and conflicting RGB settings are preserved");
    Console.WriteLine("Passed: VialRGB capabilities, settings readback, persistent save, retry and conflict detection.");

    var extended = rgbMap with { HasTrackballSettings = true };
    Require(await device.ReadTrackballSettings() == null, "old firmware without a HUD status command");
    simulated.HudSettings = new(1200, 300, 50, true, 1, 600, 3);
    Require(await device.ReadTrackballSettings() == simulated.HudSettings, "real DPI and auto settings decode in wire order");
    Require((await device.ReadTrackballHud())?.Layer == null, "legacy HUD has no manual layer status");
    simulated.HudLayer = new(0, 0, ushort.MaxValue);
    var beforeLayer = (await device.ReadTrackballHud())!.Layer!.Value;
    simulated.HudLayer = new(3, 0, 0);
    var enteredLayer = (await device.ReadTrackballHud())!.Layer!.Value;
    Require(enteredLayer.ChangeSince(beforeLayer) is (null, 3), "layer change survives counter wrap");
    simulated.HudLayer = new(0, 3, 1);
    var returnedLayer = (await device.ReadTrackballHud())!.Layer!.Value;
    Require(returnedLayer.ChangeSince(beforeLayer) is (3, 0) && returnedLayer.ChangeSince(enteredLayer) is (null, 0),
        "short momentary layer is reported even when the keyboard has already returned to the base layer");
    Require(returnedLayer.ChangeSince(returnedLayer) == null, "steady layer does not repeat the notification");
    simulated.HudLayer = new(32, 0, 2);
    Require(await device.ReadTrackballHud() is { Layer: null } hud && hud.Settings == simulated.HudSettings,
        "invalid optional layer data preserves regular setting notifications");
    simulated.HudSettings = simulated.HudSettings with { PointerDpi = 1400 };
    Require((await device.ReadTrackballSettings())?.PointerDpi == 1400, "updated DPI comes from readback");
    simulated.HudSettings = simulated.HudSettings with { AutoThreshold = 9 };
    try { await device.ReadTrackballSettings(); throw new Exception("accepted malformed HUD response"); }
    catch (IOException) { }
    var initialAuto = await device.ReadAutoLayer(extended);
    var nextAuto = new TrackballAutoLayer(true, 0);
    await device.SaveAutoLayer(extended, initialAuto, nextAuto);
    Require(await device.ReadAutoLayer(extended) == nextAuto, "auto layer allows Layer 0");
    simulated.EnableSeparateThresholds(3);
    var inheritedThresholds = await device.ReadAutoLayer(extended);
    Require(inheritedThresholds == nextAuto with { NormalThreshold = 3, PrecisionThreshold = 3 }, "precision initially inherits the previous threshold");
    var tuned = inheritedThresholds with { PrecisionThreshold = 0 };
    await device.SaveAutoLayer(extended, inheritedThresholds, tuned);
    await device.SaveAutoLayer(extended, inheritedThresholds, tuned);
    Require(await device.ReadAutoLayer(extended) == tuned && simulated.ThresholdWrites == 1,
        "precision can change independently, and acknowledging a retry avoids a duplicate write");
    try { await device.SaveAutoLayer(extended, inheritedThresholds, inheritedThresholds with { NormalThreshold = 2 });
        throw new Exception("accepted a stale write to auto thresholds"); }
    catch (IOException) { }
    simulated.HudSettings = simulated.HudSettings with { AutoThreshold = 3, PrecisionThreshold = 0 };
    Require(await device.ReadTrackballSettings() == simulated.HudSettings && await device.ReadAutoLayer(extended) == tuned,
        "HUD reports both thresholds and the stale write preserves the original");
    Console.WriteLine("Passed: separate auto thresholds, legacy inheritance, verification, retry and HUD readback.");

    Require((await device.ReadTrackballSettings())!.WritablePointerSettings == null, "legacy HUD has read-only DPI");
    simulated.HudSettings = simulated.HudSettings with { OledInfo = false };
    var originalPointer = (await device.ReadTrackballSettings())!.WritablePointerSettings!;
    var nextPointer = new TrackballPointerSettings(1800, 500, 150, 1200, true);
    await device.SavePointerSettings(extended, originalPointer, nextPointer);
    await device.SavePointerSettings(extended, originalPointer, nextPointer);
    Require((await device.ReadTrackballSettings())!.WritablePointerSettings == nextPointer && simulated.PointerWrites == 1,
        "DPI, delay, and OLED read back and retry does not duplicate the write");
    try { await device.SavePointerSettings(extended, originalPointer, nextPointer with { AutoDelay = 500 });
        throw new Exception("accepted stale pointer settings"); }
    catch (IOException) { }
    try { await device.SavePointerSettings(extended, nextPointer, nextPointer with { ScrollDpi = 149 });
        throw new Exception("accepted an unsupported DPI step"); }
    catch (InvalidDataException) { }
    Require((await device.ReadTrackballSettings())!.WritablePointerSettings == nextPointer && simulated.PointerWrites == 1,
        "rejected writes preserve the saved pointer settings");
    Console.WriteLine("Passed: pointer DPI, delay, OLED capability, conflicts and retry.");

    Require(await device.ReadOledAnimation(extended) == null, "old firmware has no OLED upload");
    simulated.SupportsOledUpload = true;
    var animation = new byte[2 * TrackballOledStatus.FrameBytes];
    BinaryPrimitives.WriteUInt16LittleEndian(animation, 80);
    BinaryPrimitives.WriteUInt16LittleEndian(animation.AsSpan(TrackballOledStatus.FrameBytes), 175);
    animation[2] = 0x81;
    animation[^1] = 0x7e;
    await device.SaveOledAnimation(extended, animation, new Progress<int>());
    var animationStatus = await device.ReadOledAnimation(extended) ?? throw new Exception("missing OLED upload capability");
    Require(simulated.SavedOledFrames.SequenceEqual(animation) &&
        animationStatus is { SavedFrames: 2, Enabled: true }, "OLED frames are transferred and committed");
    await device.SetOledAnimationEnabled(extended, false);
    Require(await device.ReadOledAnimation(extended) == animationStatus with { Enabled = false } &&
        simulated.SavedOledFrames.SequenceEqual(animation), "restoring the standard display keeps the animation");
    await device.SetOledAnimationEnabled(extended, true);
    Require(await device.ReadOledAnimation(extended) == animationStatus, "reactivating the saved animation");
    Console.WriteLine("Passed: OLED animation chunks, hash, saved mode and legacy compatibility.");
    var inherited = VialRgbSettings.Inherit;
    Require((await device.ReadLayerRgb(extended, baseline)).SequenceEqual(new[] { inherited, inherited }), "initial shared LED settings");
    simulated.LoseLayerSaveReply = true;
    try { await device.SaveLayerRgb(extended, baseline, 1, inherited, editedRgb); throw new Exception("missing layer save failure"); }
    catch (IOException) { }
    await device.SaveLayerRgb(extended, baseline, 1, inherited, editedRgb);
    Require(simulated.LayerSaves == 1 && (await device.ReadLayerRgb(extended, baseline)).SequenceEqual(new[] { inherited, editedRgb }),
        "retry keeps the saved profile and leaves the other layer inheriting");
    try { await device.SaveLayerRgb(extended, baseline, 1, inherited, baseline.Settings); throw new Exception("overwrote a changed profile"); }
    catch (IOException) { }
    await device.SaveLayerRgb(extended, baseline, 1, editedRgb, inherited);
    Require((await device.ReadLayerRgb(extended, baseline))[1] == inherited, "profile can return to shared LEDs");
    Console.WriteLine("Passed: auto-layer selection, separate LED profiles, inheritance, lost acknowledgement and conflict detection.");

    try { await device.ReadLayerMotion(extended, 0); throw new Exception("accepted unsupported motion settings"); }
    catch (IOException) { }
    simulated.SupportsMotion = true;
    Require((await device.ReadMap()) is { HasTrackballSettings: true, HasTrackballMotion: false },
        "eight-direction firmware requires an update for the four-direction editor");
    simulated.MotionDirectionCount = 4;
    var legacyMotionMap = await device.ReadMap();
    Require(legacyMotionMap is { HasTrackballMotion: true, HasTrackballMotionTuning: false },
        "previous firmware supports bindings without tuning");
    var pointerMotion = new TrackballMotionProfile(TrackballMotionMode.Pointer, 0, 0, 0, 0, 0, 0, 0, 0);
    Require(await device.ReadLayerMotion(legacyMotionMap, 1) == pointerMotion, "legacy bindings use default motion tuning");
    simulated.SupportsMotionTuning = true;
    var motionMap = await device.ReadMap();
    Require(motionMap.HasTrackballMotionTuning, "firmware advertises motion tuning");
    Require(await device.ReadLayerMotion(motionMap, 1) == pointerMotion, "unset layer defaults to normal pointer motion");
    var directionMotion = TrackballMotionProfile.FromKeys(TrackballMotionMode.DirectionKeys, [79, 5, 81, 7, 80, 9, 82, 11])
        with { Distance = 12, Repeat = true };
    try { await device.SaveLayerMotion(legacyMotionMap, 1, pointerMotion, directionMotion);
        throw new Exception("accepted tuning on older firmware"); }
    catch (IOException) { }
    simulated.LoseMotionReply = true;
    try { await device.SaveLayerMotion(motionMap, 1, pointerMotion, directionMotion); throw new Exception("missing lost reply"); }
    catch (IOException) { }
    await device.SaveLayerMotion(motionMap, 1, pointerMotion, directionMotion);
    Require(await device.ReadLayerMotion(motionMap, 1) == directionMotion && simulated.MotionWrites == 1,
        "direction order, verified save and idempotent retry");
    var blockMotion = directionMotion with { Mode = TrackballMotionMode.BlockAuto, Up = 26 };
    try { await device.SaveLayerMotion(motionMap, 1, pointerMotion, blockMotion); throw new Exception("accepted stale motion edit"); }
    catch (IOException) { }
    try { await device.SaveLayerMotion(motionMap, 1, directionMotion, directionMotion with { Right = 1 });
        throw new Exception("accepted transparency as a direction key"); }
    catch (InvalidDataException) { }
    try { await device.SaveLayerMotion(motionMap, 1, directionMotion, directionMotion with { Distance = 121 });
        throw new Exception("accepted a distance above the maximum"); }
    catch (InvalidDataException) { }
    await device.SaveLayerMotion(motionMap, 1, directionMotion, blockMotion);
    Require(await device.ReadLayerMotion(motionMap, 0) == pointerMotion && await device.ReadLayerMotion(motionMap, 1) == blockMotion &&
        simulated.MotionWrites == 2, "block mode preserves mappings and another layer's default");
    var legacyBlockMotion = await device.ReadLayerMotion(legacyMotionMap, 1);
    await device.SaveLayerMotion(legacyMotionMap, 1, legacyBlockMotion, legacyBlockMotion with { Down = 30 });
    Require(await device.ReadLayerMotion(motionMap, 1) == blockMotion with { Down = 30 },
        "a legacy binding edit preserves saved tuning");
    Console.WriteLine("Passed: per-layer motion tuning, legacy compatibility, validation, independent auto blocking and retry.");
    try { await device.SetDesktopLayer(1); throw new Exception("accepted legacy firmware"); }
    catch (IOException) { }
    simulated.DesktopSupported = true;
    await device.SetDesktopLayer(1);
    Require(simulated.DesktopLayer == 1, "apply temporary layer");
    try { await device.SetDesktopLayer(2); throw new Exception("accepted out-of-range layer"); }
    catch (IOException) { }
    await device.SetDesktopLayer(0);
    Require(simulated.DesktopLayer == 0, "release temporary layer");
    Console.WriteLine("Passed: desktop layer capability, selection and release.");
}
var sim = new SimulatedHid(13);
using (var dev = new ErgoDevice(sim, "bridge"))
{
    Require(await dev.LinkCommand(0) == (4, false), "extension handshake");
    Require(await dev.LinkCommand(1, 2, true, 0x123456) == (4, true), "layer and private signal");
    Require(sim.LinkArgs!.SequenceEqual(new byte[] { 68, 72, 1, 1, 2, 1, 0x12, 0x34, 0x56 }), "RGB bytes and layer");
    await dev.LinkCommand(2);
    Require(dev.PrivateCapacity == 1, "old extension supports one private key");
    sim.Extended = true;
    await dev.LinkCommand(0);
    Require(dev.PrivateCapacity == 7 && dev.PrivateMask == 0x42, "seven private keys");
    sim.EchoOnly = true;
    try { await dev.LinkCommand(0); throw new Exception("accepted echoed packet"); } catch (IOException) { }
}
var mouse = new FakeMouse();
var link = new MouseOverride(() => mouse);
link.Press(false, 1);
link.Press(false, 2);
Require(mouse.Mode == 1 && mouse.Dpi == 0, "mode press and repeat");
link.Release();
Require(mouse.Mode == 0 && mouse.Dpi == 2, "restore mode and live DPI");
link.Press(false, 1);
int writes = mouse.ModeWrites;
Require(link.TrySwitchMode(2) && mouse.Mode == 2 && mouse.ModeWrites == writes + 1, "switch mode directly");
link.Release();
Require(mouse.Mode == 0 && mouse.Dpi == 2, "direct switch retains original mode and DPI");
link.Press(false, 1);
mouse.FailNextMode = true;
try { link.TrySwitchMode(2); throw new Exception("expected mode error"); } catch (IOException) { }
link.Release();
Require(mouse.Mode == 0 && mouse.Dpi == 2 && !link.Pending, "recover previous target on failed mode change");
link.Press(true, 3);
Require(mouse.Mode == 0 && mouse.Dpi == 3, "DPI press");
mouse.Dpi = 1;
link.Release();
Require(mouse.Dpi == 1, "respect manual change");
link.Press(false, 2);
mouse.FailNextDpi = true;
try { link.Release(); throw new Exception("expected restore error"); } catch (IOException) { }
Require(link.Pending && mouse.Mode == 0, "partial restore retained");
link.Release();
Require(!link.Pending && mouse.Dpi == 1, "restore retry");
var oldConfig = new BridgeSettings(MouseEnabled:true, KeyboardEnabled:true, KeyboardKey:0);
oldConfig.Validate();
Require(oldConfig.Routes(true)[0x72].Number == 2 && oldConfig.Routes(false).ContainsKey(MapSignals.Private), "legacy map import");
var targets = new Dictionary<int, MapAction>();
var one = new MapAction(MapOperation.Mode, 2);
var two = new MapAction(MapOperation.Dpi, 4);
var candidates = Enumerable.Range(MapSignals.F13, 12);
int first = MapSignals.Allocate(targets, one, candidates, [0x0168, 0x4069], [0x6a]);
Require(first == 0x6b && MapSignals.Allocate(targets, one, candidates, [first], []) == first, "allocation and reuse");
int second = MapSignals.Allocate(targets, two, candidates, [first, 0x68], [0x69, 0x6a]);
Require(second != first && targets[first] == one, "separate actions");
var persisted = oldConfig.WithRoutes(false, targets);
var loadedConfig = System.Text.Json.JsonSerializer.Deserialize<BridgeSettings>(System.Text.Json.JsonSerializer.Serialize(persisted))!;
Require(loadedConfig.Routes(false)[second] == two && loadedConfig.Routes(true).ContainsKey(0x72), "persist both directions");
try { MapSignals.Allocate(targets, new(MapOperation.Mode, 3), candidates, candidates, []); throw new Exception("occupied F keys"); }
catch (InvalidOperationException) { }
var versionedMap = new ErgoBackup("yushakobo/ergo68", 2, 13, [[(ushort)first]], targets);
Require(System.Text.Json.JsonSerializer.Deserialize<ErgoBackup>(System.Text.Json.JsonSerializer.Serialize(versionedMap))!.Actions![first] == one, "portable map");
Console.WriteLine("Passed: per-key actions, legacy import, F-key collision checks, signal reuse and JSON round trip.");
Console.WriteLine("Passed: bidirectional commands, stock rejection, mode and DPI holds, readback and partial restoration.");
Console.WriteLine("Passed: 68-key matrix, VIA 9-13, shortcuts, sparse writes, readback, retry and conflict.");

sealed class SimulatedHid(int version) : MemoryStream
{
    private readonly byte[] memory = Enumerable.Range(0, 420).Select(i => (byte)(i * 17)).ToArray();
    private byte[] response = [];
    public int FailWriteResponseAt { get; set; }
    public int Writes { get; private set; }
    public bool EchoOnly { get; set; }
    public bool Extended { get; set; }
    public byte[]? LinkArgs { get; private set; }
    private static int Offset(int layer, int row, int col) => 2 * (layer * 70 + row * 7 + col);
    public ushort At(int layer, int row, int col) =>
        BinaryPrimitives.ReadUInt16BigEndian(memory.AsSpan(Offset(layer, row, col)));
    public void Set(int layer, int row, int col, ushort code) =>
        BinaryPrimitives.WriteUInt16BigEndian(memory.AsSpan(Offset(layer, row, col)), code);

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken token = default)
    {
        response = packet.ToArray();
        if (response.Length != 33 || response[0] != 0) throw new InvalidDataException();
        switch (response[1])
        {
            case 0xD7:
                LinkArgs = response[2..11];
                if (!EchoOnly) { response[11] = 0xA5; response[12] = 4; response[13] = (byte)(response[5] == 1 ? 1 : 0); }
                if (Extended && !EchoOnly) { response[14] = 0xb2; response[15] = 0x42; }
                break;
            case 0x01: response[3] = (byte)version; break;
            case 0x11: response[2] = 3; break;
            case 0x12:
                int offset = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(2));
                Array.Copy(memory, offset, response, 5, response[4]);
                break;
            case 0x04:
                BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(5), At(response[2], response[3], response[4]));
                break;
            case 0x05:
                Set(response[2], response[3], response[4], BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(5)));
                if (++Writes == FailWriteResponseAt) response[1] = 0xff;
                break;
            default: throw new InvalidDataException();
        }
        return ValueTask.CompletedTask;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> target, CancellationToken token = default)
    {
        response.CopyTo(target);
        return ValueTask.FromResult(response.Length);
    }
}

sealed class FakeMouse : ILinkMouse
{
    public string Path => "mouse";
    public int Mode, Dpi = 2;
    public bool FailNextDpi;
    public (int Profile, int DpiSlot, byte[] Raw) ReadActive() => (Mode, Dpi, []);
    public byte[] ReadProfile(int index) => Enumerable.Repeat((byte)8, 154).ToArray();
    public int ModeWrites;
    public bool FailNextMode;
    public void SelectProfile(int index)
    {
        if (FailNextMode) { FailNextMode = false; throw new IOException(); }
        ModeWrites++;
        Mode = index;
        Dpi = 0;
    }
    public void SelectDpi(int index)
    {
        if (FailNextDpi) { FailNextDpi = false; throw new IOException(); }
        Dpi = index;
    }
    public void Dispose() { }
}

sealed class SimulatedVial(int protocol) : MemoryStream
{
    // XZ-compressed synthetic definition with a 2x3 matrix, two layout options, one custom key and VialRGB.
    private static readonly byte[] Definition = Convert.FromBase64String(
        "/Td6WFoAAATm1rRGAgAhARYAAAB0L+Wj4AEeANVdAD2IiaZUdQo24YKu+noapvyi7UlKQjZecXe70FigXG+xAR7GoldDzsDFPe5T777vRnkiX6JQO5DRqXf6CLOchSC6dBQxoZC8KT8umrJybsHQuhsYB0GmDAZEorY+17Tz6arBERuOBuHsSiLhl4V5WJjtrOqw2B5Qz0c+xAr61cAyDi+jP1ifyLwqSpSbHFnRjmB6zKnyhEWdC+WaZXaH7+qajEE26pUvNLyoBd/H0ZzRcXJgrkpLTTjT0akonDvTQq/BxaXoNfjxwUplwxBIC5QsZlieqgAAAABT8OoEYnmarwAB8QGfAgAATRJcxrHEZ/sCAAAAAARZWg==");
    private readonly byte[] memory = [0, 0, 0, 1, 0, 2, 0, 3, 0, 4, 0, 5, 1, 0, 1, 1, 1, 2, 1, 3, 1, 4, 1, 5];
    private byte[] response = [];
    public uint Options { get; set; } = 1;
    public int Writes { get; private set; }
    public int RgbWrites { get; private set; }
    public int RgbSaves { get; private set; }
    public bool LoseRgbSaveReply { get; set; }
    public VialRgbSettings Rgb { get; set; } = new(14, 32, 0, 255, 64);
    public VialRgbSettings? PersistedRgb { get; private set; }
    public bool LoseLayerSaveReply { get; set; }
    public int LayerSaves { get; private set; }
    public int LoseTapDanceReplyAt { get; set; }
    public int TapDanceWrites { get; private set; }
    public byte[][] TapDanceData { get; init; } = [[0, 0, 0, 0, 0, 0, 0, 0, 200, 0], [4, 1, 0x21, 0x52, 0x29, 0, 0xd1, 0, 0x13, 1]];
    public TrackballSettings? HudSettings { get; set; }
    public KeyboardLayerStatus? HudLayer { get; set; }
    public int PointerWrites { get; private set; }
    public bool SupportsOledUpload { get; set; }
    public bool SupportsMotion { get; set; }
    public bool DesktopSupported { get; set; }
    public byte DesktopLayer { get; private set; }
    public byte MotionDirectionCount { get; set; }
    public bool SupportsMotionTuning { get; set; }
    public bool LoseMotionReply { get; set; }
    public int MotionWrites { get; private set; }
    private readonly byte[][] motionProfiles = [[0, 0, 0, 0, 0, 0, 0, 0, 0, 24, 0], [0, 0, 0, 0, 0, 0, 0, 0, 0, 24, 0]];
    public byte[] SavedOledFrames { get; private set; } = [];
    private byte[] oledDraft = [];
    private int oledReceived;
    private uint oledHash;
    private bool oledEnabled;
    public int ThresholdWrites { get; private set; }
    private TrackballAutoLayer auto = new(false, 1);
    public void EnableSeparateThresholds(byte original) => auto = auto with { NormalThreshold = original, PrecisionThreshold = original };
    private readonly byte[][] profiles = [[0xff, 0xff, 0, 0, 0, 0], [0xff, 0xff, 0, 0, 0, 0]];

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken token = default)
    {
        response = packet.ToArray();
        var payload = response.AsSpan(1);
        switch (payload[0])
        {
            case 0xfe:
                switch (payload[1])
                {
                    case 0:
                        BinaryPrimitives.WriteInt32LittleEndian(payload, protocol);
                        BinaryPrimitives.WriteUInt64LittleEndian(payload[4..], 0x1234);
                        break;
                    case 1:
                        BinaryPrimitives.WriteInt32LittleEndian(payload, Definition.Length);
                        break;
                    case 2:
                        int offset = 32 * BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
                        Definition.AsSpan(offset, Math.Min(32, Definition.Length - offset)).CopyTo(payload);
                        break;
                    case 0x0d when protocol >= 4:
                        switch (payload[2])
                        {
                            case 0:
                                payload.Clear();
                                payload[0] = (byte)TapDanceData.Length;
                                break;
                            case 1:
                                TapDanceData[payload[3]].CopyTo(payload[1..]);
                                payload[0] = 0;
                                break;
                            case 2:
                                payload.Slice(4, 10).CopyTo(TapDanceData[payload[3]]);
                                payload[0] = ++TapDanceWrites == LoseTapDanceReplyAt ? (byte)0xff : (byte)0;
                                break;
                            default: throw new InvalidDataException();
                        }
                        break;
                    default: throw new InvalidDataException();
                }
                break;
            case 0x01: payload[2] = 9; break;
            case 0x02: BinaryPrimitives.WriteUInt32BigEndian(payload[2..], Options); break;
            case 0x11: payload[1] = 2; break;
            case 0x12:
                memory.AsSpan(BinaryPrimitives.ReadUInt16BigEndian(payload[1..]), payload[3]).CopyTo(payload[4..]);
                break;
            case 0x04:
                memory.AsSpan(KeyOffset(payload), 2).CopyTo(payload[4..]);
                break;
            case 0x05:
                payload.Slice(4, 2).CopyTo(memory.AsSpan(KeyOffset(payload)));
                Writes++;
                break;
            case 0x08:
                switch (payload[1])
                {
                    case 0x40: payload[2] = 1; payload[4] = 128; break;
                    case 0x41:
                        BinaryPrimitives.WriteUInt16LittleEndian(payload[2..], Rgb.Effect);
                        payload[4] = Rgb.Speed;
                        payload[5] = Rgb.Hue;
                        payload[6] = Rgb.Saturation;
                        payload[7] = Rgb.Brightness;
                        break;
                    case 0x42:
                        payload[2..].Fill(0xff);
                        for (int i = 0; i < 4; i++)
                            BinaryPrimitives.WriteUInt16LittleEndian(payload[(2 + 2 * i)..], ((ushort[])[1, 2, 6, 14])[i]);
                        break;
                    default: throw new InvalidDataException();
                }
                break;
            case 0x07 when payload[1] == 0x41:
                Rgb = new(BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]), payload[4], payload[5], payload[6], payload[7]);
                RgbWrites++;
                break;
            case 0x09:
                PersistedRgb = Rgb;
                RgbSaves++;
                if (LoseRgbSaveReply) { payload[0] = 0xff; LoseRgbSaveReply = false; }
                break;
            case 0xd8:
                ProcessTrackball(payload);
                break;
            default: throw new InvalidDataException();
        }
        return ValueTask.CompletedTask;
    }

    private void ProcessTrackball(Span<byte> packet)
    {
        if (packet[1] != 'D' || packet[2] != 'H' || packet[3] != 1) throw new InvalidDataException();
        var data = packet[6..];
        byte action = packet[4];
        byte layer = packet[5];
        if (action is >= 8 and <= 12)
        {
            ProcessOled(action, data);
            return;
        }
        byte status = 0;
        int motionSize = action >= 15 ? 11 : 9;
        if (action is >= 13 and <= 16)
        {
            if (!SupportsMotion || (action >= 15 && !SupportsMotionTuning) || layer >= motionProfiles.Length) status = 1;
            else if (action is 14 or 16)
            {
                var currentMotion = motionProfiles[layer].AsSpan(0, motionSize);
                var next = data.Slice(motionSize, motionSize);
                if (!next.SequenceEqual(currentMotion))
                {
                    if (!data[..motionSize].SequenceEqual(currentMotion)) status = 2;
                    else
                    {
                        next.CopyTo(currentMotion);
                        MotionWrites++;
                        if (LoseMotionReply) { packet[0] = 0xff; LoseMotionReply = false; }
                    }
                }
            }
        }
        if (action == 2)
        {
            var before = new TrackballAutoLayer(data[0] == 1, data[1]);
            var after = new TrackballAutoLayer(data[2] == 1, data[3]);
            var legacy = new TrackballAutoLayer(auto.Enabled, auto.Layer);
            if (legacy == before || legacy == after) auto = auto with { Enabled = after.Enabled, Layer = after.Layer };
            else status = 2;
        }
        if (action == 6)
        {
            var before = new TrackballAutoLayer(data[0] == 1, data[1], data[2], data[3]);
            var after = new TrackballAutoLayer(data[4] == 1, data[5], data[6], data[7]);
            if (after != auto)
            {
                if (before != auto) status = 2;
                else { auto = after; ThresholdWrites++; }
            }
        }
        if (action == 4 && !data.Slice(6, 6).SequenceEqual(profiles[layer]))
        {
            if (!data[..6].SequenceEqual(profiles[layer])) status = 2;
            else
            {
                data.Slice(6, 6).CopyTo(profiles[layer]);
                LayerSaves++;
                if (LoseLayerSaveReply) { packet[0] = 0xff; LoseLayerSaveReply = false; }
            }
        }
        if (action == 7 && HudSettings?.WritablePointerSettings is { } current)
        {
            TrackballPointerSettings ReadPointerSettings(ReadOnlySpan<byte> wire) => new(
                BinaryPrimitives.ReadUInt16LittleEndian(wire), BinaryPrimitives.ReadUInt16LittleEndian(wire[2..]),
                BinaryPrimitives.ReadUInt16LittleEndian(wire[4..]), BinaryPrimitives.ReadUInt16LittleEndian(wire[6..]), wire[8] == 1);
            var before = ReadPointerSettings(data);
            var next = ReadPointerSettings(data[9..]);
            if (current != next)
            {
                if (current != before) status = 2;
                else
                {
                    HudSettings = HudSettings! with { PointerDpi = next.PointerDpi, PrecisionDpi = next.PrecisionDpi,
                        ScrollDpi = next.ScrollDpi, AutoDelay = next.AutoDelay, OledInfo = next.OledInfo };
                    PointerWrites++;
                }
            }
        }
        data.Clear();
        data[0] = 0xa6;
        data[1] = status;
        if (action == 0)
        {
            data[2] = 2;
            data[3] = SupportsMotion ? (byte)1 : (byte)0;
            data[4] = MotionDirectionCount;
            data[5] = SupportsMotionTuning ? (byte)1 : (byte)0;
            data[6] = DesktopSupported ? (byte)1 : (byte)0;
        }
        else if (action == 17 && DesktopSupported)
        {
            data[2] = DesktopLayer = layer;
            data[3] = 1;
        }
        else if (action is >= 13 and <= 16 && status != 1) motionProfiles[layer].AsSpan(0, motionSize).CopyTo(data[2..]);
        else if (action is 1 or 2 or 6)
        {
            data[2] = auto.Enabled ? (byte)1 : (byte)0;
            data[3] = auto.Layer;
            if (auto is { NormalThreshold: { } normal, PrecisionThreshold: { } precision })
            {
                data[4] = normal;
                data[5] = precision;
                data[6] = 1;
            }
        }
        else if (action is 3 or 4) profiles[layer].CopyTo(data[2..]);
        else if (action == 5 && HudSettings is { } hud)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data[2..], hud.PointerDpi);
            BinaryPrimitives.WriteUInt16LittleEndian(data[4..], hud.PrecisionDpi);
            BinaryPrimitives.WriteUInt16LittleEndian(data[6..], hud.ScrollDpi);
            data[8] = hud.AutoEnabled ? (byte)1 : (byte)0;
            data[9] = hud.AutoLayer;
            BinaryPrimitives.WriteUInt16LittleEndian(data[10..], hud.AutoDelay);
            data[12] = hud.AutoThreshold;
            if (hud.PrecisionThreshold is { } precision)
            {
                data[13] = precision;
                data[14] = 1;
            }
            if (hud.OledInfo is { } oled)
            {
                data[15] = 1;
                data[16] = oled ? (byte)1 : (byte)0;
            }
            if (HudLayer is { } layerStatus)
            {
                data[17] = 1;
                data[18] = layerStatus.Current;
                data[19] = layerStatus.Previous;
                BinaryPrimitives.WriteUInt16LittleEndian(data[20..], layerStatus.Revision);
            }
        }
        else if (action == 7 && HudSettings?.WritablePointerSettings is { } pointer)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data[2..], pointer.PointerDpi);
            BinaryPrimitives.WriteUInt16LittleEndian(data[4..], pointer.PrecisionDpi);
            BinaryPrimitives.WriteUInt16LittleEndian(data[6..], pointer.ScrollDpi);
            BinaryPrimitives.WriteUInt16LittleEndian(data[8..], pointer.AutoDelay);
            data[10] = pointer.OledInfo ? (byte)1 : (byte)0;
        }
        else data[1] = 1;
    }

    private void ProcessOled(byte action, Span<byte> data)
    {
        byte status = 0;
        if (!SupportsOledUpload) status = 1;
        else if (action == 9)
        {
            oledDraft = new byte[data[0] * TrackballOledStatus.FrameBytes];
            oledHash = BinaryPrimitives.ReadUInt32LittleEndian(data[1..]);
            oledReceived = 0;
        }
        else if (action == 10)
        {
            int offset = BinaryPrimitives.ReadUInt16LittleEndian(data);
            if (offset != oledReceived || offset >= oledDraft.Length) status = 1;
            else
            {
                int length = Math.Min(24, oledDraft.Length - offset);
                data.Slice(2, length).CopyTo(oledDraft.AsSpan(offset));
                oledReceived += length;
            }
        }
        else if (action == 11)
        {
            if (oledReceived != oledDraft.Length || data[0] * TrackballOledStatus.FrameBytes != oledReceived ||
                BinaryPrimitives.ReadUInt32LittleEndian(data[1..]) != oledHash || TrackballOledStatus.HashData(oledDraft) != oledHash)
                status = 1;
            else
            {
                SavedOledFrames = oledDraft;
                oledEnabled = true;
            }
        }
        else if (action == 12) oledEnabled = data[0] == 1;

        data.Clear();
        data[0] = 0xa6;
        data[1] = status;
        if (status != 0 || action == 10) return;
        data[2] = 1;
        data[3] = TrackballOledStatus.Width;
        data[4] = TrackballOledStatus.Height;
        data[5] = TrackballOledStatus.MaximumFrames;
        data[6] = (byte)(SavedOledFrames.Length / TrackballOledStatus.FrameBytes);
        data[7] = oledEnabled ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt32LittleEndian(data[8..], SavedOledFrames.Length == 0 ? 0 : TrackballOledStatus.HashData(SavedOledFrames));
    }

    private static int KeyOffset(ReadOnlySpan<byte> packet) => 2 * (packet[1] * 6 + packet[2] * 3 + packet[3]);

    public override ValueTask<int> ReadAsync(Memory<byte> target, CancellationToken token = default)
    {
        response.CopyTo(target);
        return ValueTask.FromResult(response.Length);
    }
}
