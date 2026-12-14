using G600Studio;

internal static class TapDanceKeymapChecks
{
    public static void Run()
    {
        OrdinaryAndOptionalActions();
        TransparentTap();
        CrossLayerSharing();
        CopyAssignment();
        CopyToSelection();
        AssignmentFailuresLeaveMapUnchanged();
        CommonTiming();
        NativeLayerTap();
        NativeModTap();
        Console.WriteLine("Passed: per-key tap dance assignments, gesture undo, shared-slot isolation, capacity and common timing.");
        Console.WriteLine("Passed: native Layer Tap and Mod Tap decoding, slot-free edits and reversible Layer Tap expansion.");
        Console.WriteLine("Passed: atomic full-key copy to a selection with independent tap dances and exact raw keycodes.");
    }

    public static async Task SaveAndReload()
    {
        const ushort sharedCode = VialTapDance.KeycodeBase + 1;
        var simulated = new SimulatedVial(6);
        using var device = new ErgoDevice(simulated, "shared-dance", KeyboardModel.Trackball61);
        var initial = await device.ReadMap();
        var shared = initial.TapDances![1];
        var layers = initial.Layers.Select(row => row.ToArray()).ToArray();
        layers[0][0] = layers[1][0] = sharedCode;
        layers[0][1] = 0x431d;
        await device.SaveChanges(initial, layers);

        var current = await device.ReadMap();
        var definitions = current.TapDances!.ToArray();
        Require(TapDanceKeymap.Assign(layers, definitions, 1, new HashSet<int> { 0 }, TapDanceAction.DoubleTap, 0x002a, 200),
            "a loaded shared definition can be split before save");
        await device.SaveChanges(current, layers, definitions);
        var reloaded = await device.ReadMap();
        Require(reloaded.Layers[0][0] == sharedCode && reloaded.Layers[1][0] == VialTapDance.KeycodeBase && reloaded.Layers[0][1] == 0x431d &&
            reloaded.TapDances is [var split, var original] && original == shared && split == shared with { DoubleTap = 0x002a } &&
            simulated.TapDanceWrites == 1 && simulated.Writes == 4,
            "saving and reloading changes only the selected physical key and its new definition");
        Console.WriteLine("Passed: per-key tap dance isolation through simulated-device save and reload.");
    }

    private static void OrdinaryAndOptionalActions()
    {
        const ushort term = 230;
        ushort[][] baseline = [[0x0004, 0x002c, 0xf123], [0x0001, 0x0000, 0xf123]];
        var layers = baseline.Select(row => row.ToArray()).ToArray();
        var baselineDefinitions = new VialTapDance[3];
        var definitions = baselineDefinitions.ToArray();
        var first = new HashSet<int> { 0 };
        var second = new HashSet<int> { 1 };
        var both = new HashSet<int> { 0, 1 };

        Require(Actions(layers, definitions, 0, 0, term) == new VialTapDance(0x0004, 0, 0, 0, term), "an ordinary key exposes its raw tap and empty optional actions");
        Require(TapDanceKeymap.Assign(layers, definitions, 0, first, TapDanceAction.Tap, 0x0105, term) &&
            layers[0][0] == 0x0105 && definitions.SequenceEqual(baselineDefinitions), "changing an ordinary tap uses its full keycode without consuming a dance slot");
        Require(!TapDanceKeymap.Assign(layers, definitions, 0, first, TapDanceAction.Hold, 0, term), "clearing an already empty optional action is a no-op");

        Require(TapDanceKeymap.Assign(layers, definitions, 0, both, TapDanceAction.DoubleTap, 0x0029, term), "assigning a double tap to two keys");
        Require(layers[0][0] != layers[0][1] && TapDanceKeymap.IsAssigned(layers[0][0], definitions) &&
            TapDanceKeymap.IsAssigned(layers[0][1], definitions), "keys with different taps require independent definitions");
        Require(Actions(layers, definitions, 0, 0, term) == new VialTapDance(0x0105, 0, 0x0029, 0, term) &&
            Actions(layers, definitions, 0, 1, term) == new VialTapDance(0x002c, 0, 0x0029, 0, term), "creating dances preserves individual taps and retains the chosen timing");
        Require(layers[0][2] == baseline[0][2] && layers[1].SequenceEqual(baseline[1]), "bulk editing leaves other keys and layers unchanged");

        Require(TapDanceKeymap.Assign(layers, definitions, 0, first, TapDanceAction.Hold, 0x00e1, term) &&
            TapDanceKeymap.Assign(layers, definitions, 0, first, TapDanceAction.TapHold, 0x00d1, term), "hold and tap-hold can be assigned on the same key");
        Require(Actions(layers, definitions, 0, 0, term) == new VialTapDance(0x0105, 0x00e1, 0x0029, 0x00d1, term), "each optional assignment keeps the other actions");
        Require(TapDanceKeymap.Restore(layers, definitions, baseline, baselineDefinitions, 0, first, TapDanceAction.DoubleTap, term) &&
            Actions(layers, definitions, 0, 0, term) == new VialTapDance(0x0105, 0x00e1, 0, 0x00d1, term), "undo restores only the chosen action");
        Require(TapDanceKeymap.Restore(layers, definitions, baseline, baselineDefinitions, 0, first, TapDanceAction.Tap, term) &&
            Actions(layers, definitions, 0, 0, term) == new VialTapDance(0x0004, 0x00e1, 0, 0x00d1, term), "undo restores the original ordinary tap inside the dance");
        Require(TapDanceKeymap.Assign(layers, definitions, 0, first, TapDanceAction.Hold, 0, term) &&
            TapDanceKeymap.Assign(layers, definitions, 0, first, TapDanceAction.TapHold, 0, term) &&
            layers[0][0] == 0x0004, "clearing the last optional action restores an ordinary tap keycode");
        Require(TapDanceKeymap.Restore(layers, definitions, baseline, baselineDefinitions, 0, second, TapDanceAction.DoubleTap, term) &&
            layers[0].SequenceEqual(baseline[0]), "undo can remove the last optional action too");
    }

    private static void CrossLayerSharing()
    {
        const ushort baseCode = VialTapDance.KeycodeBase;
        const ushort term = 260;
        var shared = new VialTapDance(0x002c, 0x5221, 0x0028, 0x00d1, term);
        var dormant = new VialTapDance(0x0006, 0x00e0, 0, 0, 175);
        VialTapDance[] baselineDefinitions = [shared, dormant, default];
        ushort[][] baseline = [[baseCode, 0x57ff], [baseCode, 0x0001]];
        var definitions = baselineDefinitions.ToArray();
        var layers = baseline.Select(row => row.ToArray()).ToArray();
        var key = new HashSet<int> { 0 };

        Require(TapDanceKeymap.Assign(layers, definitions, 1, key, TapDanceAction.DoubleTap, 0x0029, 200), "a shared dance can be edited for just one layer's key");
        Require(layers[0][0] == baseCode && layers[1][0] == baseCode + 2 && definitions[0] == shared && definitions[1] == dormant &&
            definitions[2] == shared with { DoubleTap = 0x0029 }, "splitting a shared slot preserves its timing, other layer and an unused preconfigured slot");
        Require(TapDanceKeymap.Assign(layers, definitions, 0, key, TapDanceAction.DoubleTap, 0x0029, 200) &&
            layers[0][0] != layers[1][0] && Actions(layers, definitions, 0, 0, term) == Actions(layers, definitions, 1, 0, term),
            "identical behaviors still use independent firmware slots");
        Require(TapDanceKeymap.Restore(layers, definitions, baseline, baselineDefinitions, 0, key, TapDanceAction.DoubleTap, term) &&
            Actions(layers, definitions, 0, 0, term) == shared &&
            Actions(layers, definitions, 1, 0, term) == shared with { DoubleTap = 0x0029 }, "undo restores one key's old action and leaves the other key's edit in place");
        Require(TapDanceKeymap.Restore(layers, definitions, baseline, baselineDefinitions, 1, key, TapDanceAction.DoubleTap, term) &&
            layers[0][0] == baseCode && layers[1][0] == baseCode && definitions.SequenceEqual(baselineDefinitions),
            "undo can restore a legacy shared assignment and its original dormant definition");
        Require(!TapDanceKeymap.IsAssigned(layers[0][1], definitions) &&
            TapDanceKeymap.ActionCode(layers[0][1], definitions, TapDanceAction.Tap) == 0x57ff,
            "an unknown keycode remains a raw tap instead of referring to another definition");
    }

    private static void CopyAssignment()
    {
        const ushort baseCode = VialTapDance.KeycodeBase;
        const ushort term = 220;
        var dance = new VialTapDance(0x002c, 0x00e1, 0x0028, 0x00d1, term);
        VialTapDance[] definitions = [dance, default];
        ushort[][] layers = [[baseCode, 0x0005], [0x0004, 0xf123]];
        var source = new KeyMapSlot(0, 0);
        var destination = new KeyMapSlot(1, 0);
        Require(TapDanceKeymap.Copy(layers, definitions, source, destination) &&
            layers[0][0] != layers[1][0] && Actions(layers, definitions, 1, 0, term) == dance,
            "copying a physical key across layers copies its actions into a distinct firmware slot");
        Require(TapDanceKeymap.Assign(layers, definitions, 1, new HashSet<int> { 0 }, TapDanceAction.Hold, 0x00e0, term) &&
            Actions(layers, definitions, 0, 0, term) == dance &&
            Actions(layers, definitions, 1, 0, term) == dance with { Hold = 0x00e0 }, "editing a copied dance leaves its original key unchanged");
        ExpectRejected(() => TapDanceKeymap.Copy(layers, definitions, source, new(1, 1)),
            "copying a dance requires a slot for the destination");
        Require(layers[1][1] == 0xf123, "a failed dance copy preserves the destination keycode");
    }

    private static void CopyToSelection()
    {
        const ushort baseCode = VialTapDance.KeycodeBase;
        var dance = new VialTapDance(0x0104, 0x5221, 0x0028, 0x00d1, 290);
        var shared = new VialTapDance(0x0006, 0x00e1, 0, 0, 175);
        var source = new KeyMapSlot(0, 0);
        VialTapDance[] definitions = [dance, shared, default, default, default, dance];
        ushort[][] layers = [[baseCode, baseCode + 1, baseCode + 1, 0x431d, baseCode, baseCode + 5], [baseCode + 1, baseCode]];
        var selection = new HashSet<int> { 0, 1, 3, 4, 5 };
        Require(TapDanceKeymap.CopyToSelection(layers, definitions, source, 0, selection), "bulk copying all four tap dance actions and their timing");
        Require(layers[0][0] == baseCode && layers[0][2] == baseCode + 1 && layers[0][5] == baseCode + 5 &&
            layers[1].SequenceEqual(new ushort[] { baseCode + 1, baseCode }) && definitions[0] == dance && definitions[1] == shared,
            "bulk copying leaves the source, unrelated shared assignments and an identical independent destination unchanged");
        int[] copiedKeys = [1, 3, 4];
        Require(copiedKeys.Select(key => layers[0][key]).Distinct().Count() == copiedKeys.Length &&
            copiedKeys.All(key => layers[0][key] != baseCode && Actions(layers, definitions, 0, key, 0) == dance),
            "every copied key has an independent slot, including a selected legacy reference to the source's slot");
        Require(!TapDanceKeymap.CopyToSelection(layers, definitions, source, 0, selection), "reapplying an identical bulk copy is a no-op");

        ushort[][] fullLayers = [[baseCode, 0x0004, 0x0005]];
        VialTapDance[] fullDefinitions = [dance, default];
        var destinations = new HashSet<int> { 1, 2 };
        ExpectRejected(() => TapDanceKeymap.CopyToSelection(fullLayers, fullDefinitions, source, 0, destinations),
            "insufficient tap dance capacity rejects the whole bulk copy");
        Require(fullLayers[0].SequenceEqual(new ushort[] { baseCode, 0x0004, 0x0005 }) &&
            fullDefinitions.SequenceEqual(new[] { dance, default }), "the copy does not stage the first write when a later target cannot be assigned");

        foreach (ushort code in new ushort[] { 0, 1, 0x431d, 0x3304, 0x57ff, 0xf123 })
        {
            ushort[][] rawLayers = [[code], [baseCode, 0x0004, 0x0005]];
            Require(TapDanceKeymap.CopyToSelection(rawLayers, fullDefinitions, source, 1, destinations) &&
                rawLayers[1].SequenceEqual(new ushort[] { baseCode, code, code }) && fullDefinitions.SequenceEqual(new[] { dance, default }),
                "copy preserves the exact raw code and does not edit tap dance definitions");
        }
    }

    private static void TransparentTap()
    {
        const ushort term = 200;
        ushort[][] baseline = [[0x002c], [0x0001]];
        var layers = baseline.Select(row => row.ToArray()).ToArray();
        VialTapDance[] baselineDefinitions = [default];
        var definitions = baselineDefinitions.ToArray();
        var key = new HashSet<int> { 0 };

        Require(TapDanceKeymap.Assign(layers, definitions, 1, key, TapDanceAction.Hold, 0x00e1, term) &&
            Actions(layers, definitions, 1, 0, term) == new VialTapDance(0x002c, 0x00e1, 0, 0, term),
            "the ordinary starting tap for a transparent key comes from its base layer");
        Require(TapDanceKeymap.Restore(layers, definitions, baseline, baselineDefinitions, 1, key, TapDanceAction.Hold, term) &&
            layers[1][0] == 0x0001 && definitions.SequenceEqual(baselineDefinitions),
            "undo restores transparency and clears the staged definition");
    }

    private static void AssignmentFailuresLeaveMapUnchanged()
    {
        const ushort baseCode = VialTapDance.KeycodeBase;
        ushort[][] layers = [[0x0004, 0x0005]];
        VialTapDance[] definitions = [default];
        var both = new HashSet<int> { 0, 1 };
        ExpectRejected(() => TapDanceKeymap.Assign(layers, definitions, 0, both, TapDanceAction.Hold, 0x00e0, 220),
            "capacity exhaustion should reject the entire batch");
        Require(layers[0].SequenceEqual(new ushort[] { 0x0004, 0x0005 }) && definitions[0] == default,
            "capacity exhaustion leaves the keycodes and partially planned definitions unchanged");
        ExpectRejected(() => TapDanceKeymap.Assign(layers, definitions, 0, both, TapDanceAction.DoubleTap, baseCode, 220),
            "a nested dance output should be rejected");
        Require(layers[0].SequenceEqual(new ushort[] { 0x0004, 0x0005 }) && definitions[0] == default,
            "a rejected gesture leaves the whole batch unchanged");

        ushort[][] sharedLayers = [[baseCode], [baseCode]];
        var shared = new VialTapDance(0x0004, 0x00e0, 0, 0, 240);
        VialTapDance[] sharedDefinitions = [shared];
        ExpectRejected(() => TapDanceKeymap.Assign(sharedLayers, sharedDefinitions, 0, new HashSet<int> { 0 }, TapDanceAction.Hold, 0x00e1, 220),
            "editing one use of a shared slot needs available capacity");
        Require(sharedDefinitions[0] == shared && sharedLayers.All(row => row[0] == baseCode),
            "lack of a free slot never changes an unselected key's behavior");
    }

    private static void CommonTiming()
    {
        const ushort baseCode = VialTapDance.KeycodeBase;
        VialTapDance[] definitions = [new(0x0004, 0x00e0, 0, 0, 250), new(0x0005, 0, 0x0029, 0, 280), new(0x002c, 0, 0, 0x00d1, 280)];
        ushort[][] layers = [[baseCode, baseCode, baseCode], [baseCode + 1, baseCode + 2, 0x431d]];
        var before = definitions.ToArray();
        Require(TapDanceKeymap.CommonTerm(layers, definitions) == 280, "common timing uses distinct assigned definitions instead of counting duplicate key references");
        Require(TapDanceKeymap.CommonTerm([[0x0004]], definitions) == 250, "with no assignments the first firmware definition provides the default timing");
        Require(TapDanceKeymap.CommonTerm([[0x0004]], []) == 200, "missing firmware tap dance settings use the standard term");
        TapDanceKeymap.SetCommonTerm(definitions, 310);
        Require(definitions.SequenceEqual(before.Select(entry => entry with { TappingTerm = 310 })) &&
            TapDanceKeymap.CommonTerm(layers, definitions) == 310 && layers[1][2] == 0x431d,
            "setting common timing keeps all existing action fields and opaque keycodes");
    }

    private static void NativeLayerTap()
    {
        const ushort original = 0x431d, z = 0x001d, x = 0x001b, layer3 = 0x5223, layer2 = 0x5222, escape = 0x0029;
        const ushort term = 200, widerTerm = 310;
        ushort[][] baseline = [[original, original], [original, 0x0001], [0x0000, 0x0000], [0x0000, 0x0000]];
        var layers = baseline.Select(row => row.ToArray()).ToArray();
        VialTapDance[] baselineDefinitions = [new(0, 0, 0, 0, term), default];
        var definitions = baselineDefinitions.ToArray();
        var key = new HashSet<int> { 0 };

        Require(Actions(layers, definitions, 0, 0, term, modern: true) == new VialTapDance(z, layer3, 0, 0, term) &&
            layers[0][0] == original && definitions.SequenceEqual(baselineDefinitions), "reading the Z/L3 actions preserves the original layer-tap keycode");
        Require(TapDanceKeymap.ActionCode(original, definitions, TapDanceAction.Hold, modern: false) == 0x5103,
            "legacy firmware exposes the same layer with its own momentary-layer keycode");
        Require(TapDanceKeymap.Assign(layers, definitions, 0, key, TapDanceAction.Tap, x, term, modern: true) &&
            layers[0][0] == 0x431b &&
            TapDanceKeymap.Assign(layers, definitions, 0, key, TapDanceAction.Hold, layer2, term, modern: true) &&
            layers[0][0] == 0x421b && definitions.SequenceEqual(baselineDefinitions), "editing either native action keeps the other and does not use a dance slot");
        Require(TapDanceKeymap.Restore(layers, definitions, baseline, baselineDefinitions, 0, key, TapDanceAction.Hold, term, modern: true) &&
            layers[0][0] == 0x431b &&
            TapDanceKeymap.Restore(layers, definitions, baseline, baselineDefinitions, 0, key, TapDanceAction.Tap, term, modern: true) &&
            layers[0][0] == original && definitions.SequenceEqual(baselineDefinitions), "undo of native actions restores the exact combined code");

        var originalMap = new ErgoMap("simulated", 9, baseline, TapDances: baselineDefinitions);
        Require(TapDanceKeymap.Assign(layers, definitions, 0, key, TapDanceAction.DoubleTap, escape, term, modern: true, baseline: originalMap) &&
            TapDanceKeymap.Assign(layers, definitions, 0, key, TapDanceAction.DoubleTap, 0, term, modern: true, baseline: originalMap) &&
            layers[0][0] == original && definitions.SequenceEqual(baselineDefinitions),
            "explicitly clearing a staged double tap restores the loaded key and releases its dance definition");

        Require(TapDanceKeymap.Assign(layers, definitions, 0, key, TapDanceAction.DoubleTap, escape, term, modern: true) &&
            TapDanceKeymap.IsAssigned(layers[0][0], definitions) &&
            Actions(layers, definitions, 0, 0, term, modern: true) == new VialTapDance(z, layer3, escape, 0, term),
            "adding a double tap uses a dance definition and retains both original native actions");
        TapDanceKeymap.SetCommonTerm(definitions, widerTerm);
        Require(layers[0][1] == original && layers[1][0] == original &&
            Actions(layers, definitions, 0, 0, term, modern: true).TappingTerm == widerTerm,
            "tap dance timing changes leave native keys untouched");
        Require(TapDanceKeymap.Assign(layers, definitions, 0, key, TapDanceAction.Tap, x, widerTerm, modern: true) &&
            TapDanceKeymap.Restore(layers, definitions, baseline, baselineDefinitions, 0, key, TapDanceAction.DoubleTap, widerTerm, modern: true) &&
            layers[0][0] == 0x431b, "undo of the double tap returns to native encoding while keeping the edited tap");
        Require(TapDanceKeymap.Restore(layers, definitions, baseline, baselineDefinitions, 0, key, TapDanceAction.Tap, widerTerm, modern: true) &&
            layers[0][0] == original && definitions.SequenceEqual(baselineDefinitions.Select(entry => entry with { TappingTerm = widerTerm })),
            "all original native actions can be restored without dropping the new common timing");
    }

    private static void NativeModTap()
    {
        const ushort z = 0x001d, rightControlShift = 0x1300, term = 200;
        (ushort Code, ushort Hold, bool Modern)[] cases = [
            (0x211d, 0x00e0, true), (0x311d, 0x00e4, true), (0x231d, 0x0300, true), (0x331d, rightControlShift, true),
            (0x611d, 0x00e0, false), (0x711d, 0x00e4, false), (0x731d, rightControlShift, false)
        ];
        foreach (var (code, expectedHold, modern) in cases)
        {
            Require(TapDanceKeymap.TryDecodeTapHold(code, modern, out ushort tap, out ushort hold) && tap == z && hold == expectedHold,
                $"mod-tap {code:X4} preserves modifier side and combination");
        }
        Require(!TapDanceKeymap.TryDecodeTapHold(0x731d, true, out _, out _) && !TapDanceKeymap.TryDecodeTapHold(0x331d, false, out _, out _),
            "different QMK generations use distinct mod-tap ranges");
        Require(!TapDanceKeymap.TryDecodeTapHold(0x2100, true, out _, out _) && !TapDanceKeymap.TryDecodeTapHold(0x2101, true, out _, out _),
            "one-shot and toggle modifier codes stay distinct from mod-tap");

        foreach (bool modern in new[] { true, false })
        {
            ushort original = modern ? (ushort)0x311d : (ushort)0x711d;
            ushort combined = modern ? (ushort)0x331d : (ushort)0x731d;
            ushort[][] baseline = [[original]];
            ushort[][] layers = [[original]];
            var key = new HashSet<int> { 0 };
            Require(TapDanceKeymap.Assign(layers, [], 0, key, TapDanceAction.Hold, rightControlShift, term, modern) && layers[0][0] == combined,
                "editing a sided modifier combination works with no available dance slots");
            VialTapDance[] definitions = [default];
            ExpectRejected(() => TapDanceKeymap.Assign(layers, definitions, 0, key, TapDanceAction.DoubleTap, 0x0029, term, modern),
                "a multi-modifier hold cannot be expanded to a dance if it would change the hold behavior");
            Require(layers[0][0] == combined && definitions[0] == default, "a rejected expansion preserves the combined key and unused slot");
            Require(TapDanceKeymap.Restore(layers, [], baseline, [], 0, key, TapDanceAction.Hold, term, modern) && layers[0][0] == original,
                "undo returns the exact sided mod-tap in either QMK generation");
        }
    }

    private static VialTapDance Actions(ushort[][] layers, VialTapDance[] definitions, int layer, int key, ushort ordinaryTerm, bool? modern = null)
    {
        ushort code = layers[layer][key];
        ushort term = TapDanceKeymap.IsAssigned(code, definitions) ? definitions[code - VialTapDance.KeycodeBase].TappingTerm : ordinaryTerm;
        return new(TapDanceKeymap.ActionCode(code, definitions, TapDanceAction.Tap, modern),
            TapDanceKeymap.ActionCode(code, definitions, TapDanceAction.Hold, modern),
            TapDanceKeymap.ActionCode(code, definitions, TapDanceAction.DoubleTap, modern),
            TapDanceKeymap.ActionCode(code, definitions, TapDanceAction.TapHold, modern), term);
    }

    private static void ExpectRejected(Action edit, string reason)
    {
        try { edit(); }
        catch (InvalidOperationException) { return; }
        throw new Exception(reason);
    }

    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }
}
