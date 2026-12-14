using System.Numerics;

namespace G600Studio;

internal enum TapDanceAction { Tap, Hold, DoubleTap, TapHold }

internal static class TapDanceKeymap
{
    private readonly record struct Edit(int Key, int Source, ushort PlainCode, VialTapDance? Dance, int BaselineSlot = -1);

    public static bool IsAssigned(ushort keycode, VialTapDance[] definitions) => Slot(keycode, definitions) >= 0;

    public static ushort ActionCode(ushort keycode, VialTapDance[] definitions, TapDanceAction action, bool? modern = null)
    {
        int slot = Slot(keycode, definitions);
        if (slot >= 0) return ReadAction(definitions[slot], action);
        if (modern is bool format && TryDecodeTapHold(keycode, format, out ushort tap, out ushort hold))
            return action switch { TapDanceAction.Tap => tap, TapDanceAction.Hold => hold, _ => 0 };
        return action == TapDanceAction.Tap ? keycode : (ushort)0;
    }

    public static bool TryDecodeTapHold(ushort keycode, bool modern, out ushort tap, out ushort hold)
    {
        int packedTap = keycode & 0xff;
        if ((keycode & 0xf000) == 0x4000 && packedTap <= 0xe7 && packedTap != 1)
        {
            tap = (ushort)packedTap;
            hold = (ushort)(MomentaryBase(modern) + ((keycode >> 8) & 0xf));
            return true;
        }

        int mods = (keycode >> 8) & 0x1f;
        int mask = mods & 0xf;
        // QMK uses the first two low-byte values for one-shot and toggle modifiers.
        if ((keycode & 0xe000) == ModTapBase(modern) && mask != 0 && packedTap is >= 2 and <= 0xe7)
        {
            tap = (ushort)packedTap;
            hold = ModifierCode(mods);
            return true;
        }

        tap = hold = 0;
        return false;
    }

    public static ushort CommonTerm(ushort[][] layers, VialTapDance[] definitions)
    {
        var assigned = layers.SelectMany(row => row).Select(code => Slot(code, definitions)).Where(slot => slot >= 0)
            .Distinct().Select(slot => definitions[slot].TappingTerm).GroupBy(term => term)
            .OrderByDescending(group => group.Count()).FirstOrDefault();
        return assigned?.Key ?? (definitions is [{ TappingTerm: > 0 } first, ..] ? first.TappingTerm : (ushort)200);
    }

    public static void SetCommonTerm(VialTapDance[] definitions, ushort term)
    {
        for (int slot = 0; slot < definitions.Length; slot++)
            definitions[slot] = definitions[slot] with { TappingTerm = term };
    }

    public static bool Assign(ushort[][] layers, VialTapDance[] definitions, int layer, IReadOnlySet<int> keys,
        TapDanceAction action, ushort code, ushort commonTerm, bool? modern = null, ErgoMap? baseline = null)
    {
        if (IsTapDanceCode(code)) throw new InvalidOperationException("タップダンスを動作の割り当て先には指定できません。");
        if (code == 1 && action != TapDanceAction.Tap)
            throw new InvalidOperationException("タップダンスの動作には透過を指定できません。");

        bool format = modern.GetValueOrDefault();
        var changes = new List<Edit>();
        foreach (int key in keys.Order())
        {
            ushort current = layers[layer][key];
            int source = Slot(current, definitions);
            bool native = modern.HasValue && TryDecodeTapHold(current, format, out _, out _);
            if (action == TapDanceAction.Tap && ((source < 0 && !native) || code == 1))
            {
                if (current != code) changes.Add(new(key, source, code, null));
                continue;
            }
            if (ActionCode(current, definitions, action, modern) == code) continue;

            var entry = source >= 0 ? definitions[source] : NewDance(layers, definitions, layer, key, commonTerm, modern);
            var next = WithAction(entry, action, code);
            ushort originalCode = baseline?.Layers[layer][key] ?? 0;
            ushort originalTap = 0, originalHold = 0;
            bool expandedNative = modern.HasValue && source >= 0 &&
                TryDecodeTapHold(originalCode, format, out originalTap, out originalHold);
            if ((native || expandedNative) && TryEncodeTapHold(next, format, out ushort combined))
            {
                if (expandedNative && next.Tap == originalTap && next.Hold == originalHold) combined = originalCode;
                changes.Add(new(key, source, combined, null));
                continue;
            }
            if (native || expandedNative) next = PrepareNativeConversion(next);
            bool useDance = action == TapDanceAction.Tap || HasOtherActions(next);
            changes.Add(new(key, source, next.Tap, useDance ? next : null));
        }
        if (baseline?.TapDances is not { } baselineDefinitions) return Apply(layers, definitions, layer, changes);
        ushort? keepTerm = commonTerm == CommonTerm(baseline.Layers, baselineDefinitions) ? null : commonTerm;
        return Apply(layers, definitions, layer, changes, baselineDefinitions, keepTerm);
    }

    public static bool Copy(ushort[][] layers, VialTapDance[] definitions, KeyMapSlot source, KeyMapSlot destination) =>
        CopyToSelection(layers, definitions, source, destination.Layer, new HashSet<int> { destination.Key });

    public static bool CopyToSelection(ushort[][] layers, VialTapDance[] definitions, KeyMapSlot source,
        int destinationLayer, IReadOnlySet<int> targets)
    {
        if (targets.Count == 0) return false;
        ushort sourceCode = layers[source.Layer][source.Key];
        int sourceSlot = Slot(sourceCode, definitions);
        VialTapDance? dance = sourceSlot >= 0 ? definitions[sourceSlot] : null;
        int[] references = new int[definitions.Length];
        if (dance.HasValue)
        {
            foreach (var row in layers)
            foreach (ushort code in row)
            {
                int slot = Slot(code, definitions);
                if (slot >= 0) references[slot]++;
            }
        }

        var changes = new List<Edit>();
        foreach (int key in targets.Order())
        {
            if (destinationLayer == source.Layer && key == source.Key) continue;
            ushort destinationCode = layers[destinationLayer][key];
            int destinationSlot = Slot(destinationCode, definitions);
            if (dance is { } behavior)
            {
                if (destinationSlot >= 0 && references[destinationSlot] == 1 && definitions[destinationSlot] == behavior)
                    continue;
            }
            else if (destinationCode == sourceCode) continue;
            changes.Add(new(key, destinationSlot, sourceCode, dance));
        }

        return Apply(layers, definitions, destinationLayer, changes);
    }

    public static bool Restore(ushort[][] layers, VialTapDance[] definitions, ushort[][] baselineLayers,
        VialTapDance[] baselineDefinitions, int layer, IReadOnlySet<int> keys, TapDanceAction action, ushort commonTerm,
        bool? modern = null)
    {
        bool format = modern.GetValueOrDefault();
        var changes = new List<Edit>();
        foreach (int key in keys.Order())
        {
            ushort current = layers[layer][key], baseline = baselineLayers[layer][key];
            int source = Slot(current, definitions), baselineSlot = Slot(baseline, baselineDefinitions);
            bool currentNative = modern.HasValue && TryDecodeTapHold(current, format, out _, out _);
            ushort baselineTap = 0, baselineHold = 0;
            bool baselineNative = modern.HasValue && TryDecodeTapHold(baseline, format, out baselineTap, out baselineHold);
            bool usesNative = currentNative || baselineNative;
            ushort wanted = ActionCode(baseline, baselineDefinitions, action, modern);
            if (wanted == ActionCode(current, definitions, action, modern)) continue;

            if (action == TapDanceAction.Tap && source < 0 && baselineSlot < 0 && !usesNative)
            {
                changes.Add(new(key, source, baseline, null));
                continue;
            }

            var entry = source >= 0 ? definitions[source] : NewDance(layers, definitions, layer, key, commonTerm, modern);
            if (wanted == 1)
            {
                // Vial registers dance outputs directly. Use the base layer while other gestures are enabled.
                if (baselineSlot < 0 && !HasOtherActions(entry))
                {
                    changes.Add(new(key, source, baseline, null));
                    continue;
                }
                if (baselineSlot < 0) wanted = BaseTap(layers, definitions, key, modern);
            }

            var next = WithAction(entry, action, wanted);
            ushort plain = next.Tap;
            if (baseline == 1 && (plain == BaseTap(layers, definitions, key, modern) ||
                plain == BaseTap(baselineLayers, baselineDefinitions, key, modern)))
                plain = baseline;
            if (usesNative && baselineSlot < 0 && TryEncodeTapHold(next, format, out ushort combined))
            {
                bool matchesBaseline = baselineNative && next.Tap == baselineTap && next.Hold == baselineHold;
                ushort restored = matchesBaseline ? baseline : next.Hold == 0 ? plain : combined;
                changes.Add(new(key, source, restored, null));
                continue;
            }
            if (usesNative) next = PrepareNativeConversion(next);
            bool useDance = baselineSlot >= 0 || HasOtherActions(next);
            changes.Add(new(key, source, plain, useDance ? next : null, baselineSlot));
        }

        ushort? keepTerm = commonTerm == CommonTerm(baselineLayers, baselineDefinitions) ? null : commonTerm;
        return Apply(layers, definitions, layer, changes, baselineDefinitions, keepTerm);
    }

    private static bool Apply(ushort[][] layers, VialTapDance[] definitions, int layer, List<Edit> changes,
        VialTapDance[]? baselineDefinitions = null, ushort? keepTerm = null)
    {
        if (changes.Count == 0) return false;
        var nextRow = layers[layer].ToArray();
        var nextDefinitions = definitions.ToArray();
        var changedKeys = changes.Select(edit => edit.Key).ToHashSet();
        var used = new HashSet<int>();
        for (int row = 0; row < layers.Length; row++)
        for (int key = 0; key < layers[row].Length; key++)
        {
            if (row == layer && changedKeys.Contains(key)) continue;
            int slot = Slot(layers[row][key], definitions);
            if (slot >= 0) used.Add(slot);
        }

        var allocate = new List<Edit>();
        foreach (var edit in changes)
        {
            if (edit.Dance is not { } dance) nextRow[edit.Key] = edit.PlainCode;
            else if (edit.BaselineSlot >= 0 && nextDefinitions[edit.BaselineSlot] == dance)
            {
                // Restore only the original key's existing association, including legacy shared slots.
                used.Add(edit.BaselineSlot);
                nextRow[edit.Key] = SlotCode(edit.BaselineSlot);
            }
            else allocate.Add(edit);
        }

        // A slot carries mutable tap/hold state in firmware. Reserve each slot for one independent key.
        var free = Enumerable.Range(0, definitions.Length).Where(slot => !used.Contains(slot)).ToHashSet();
        var unassigned = new List<Edit>();
        foreach (var edit in allocate)
        {
            if (free.Remove(edit.Source)) Store(edit, edit.Source);
            else unassigned.Add(edit);
        }
        foreach (var edit in unassigned)
        {
            var candidates = free.Order();
            int slot = candidates.FirstOrDefault(index => nextDefinitions[index] == edit.Dance, -1);
            if (slot < 0) slot = candidates.FirstOrDefault(index => nextDefinitions[index].Tap == 0 && !HasOtherActions(nextDefinitions[index]), -1);
            if (slot < 0) slot = candidates.FirstOrDefault(-1);
            if (slot < 0) throw new InvalidOperationException("タップダンスを割り当てられる空きがありません。不要な割り当てを外してください。");
            free.Remove(slot);
            Store(edit, slot);
        }

        if (baselineDefinitions != null)
        {
            foreach (int slot in changes.Select(edit => edit.Source).Distinct().Where(free.Contains))
            {
                var baseline = baselineDefinitions[slot];
                nextDefinitions[slot] = keepTerm.HasValue ? baseline with { TappingTerm = keepTerm.Value } : baseline;
            }
        }

        if (nextRow.AsSpan().SequenceEqual(layers[layer]) && nextDefinitions.AsSpan().SequenceEqual(definitions)) return false;
        nextDefinitions.CopyTo(definitions, 0);
        nextRow.CopyTo(layers[layer], 0);
        return true;

        void Store(Edit edit, int slot)
        {
            nextDefinitions[slot] = edit.Dance!.Value;
            nextRow[edit.Key] = SlotCode(slot);
        }
    }

    private static VialTapDance NewDance(ushort[][] layers, VialTapDance[] definitions, int layer, int key, ushort term, bool? modern)
    {
        ushort tap = layers[layer][key];
        if (modern is bool format && TryDecodeTapHold(tap, format, out ushort nativeTap, out ushort hold))
            return new(nativeTap, hold, 0, 0, term);
        if (tap == 1) tap = BaseTap(layers, definitions, key, modern);
        if (IsTapDanceCode(tap) || (modern is bool protocol && IsTapHoldRange(tap, protocol)))
            throw new InvalidOperationException("現在のキーコードはタップダンスの動作として引き継げません。");
        return new(tap, 0, 0, 0, term);
    }

    public static ushort BaseTap(ushort[][] layers, VialTapDance[] definitions, int key, bool? modern = null)
    {
        ushort tap = ActionCode(layers[0][key], definitions, TapDanceAction.Tap, modern);
        return tap == 1 || IsTapDanceCode(tap) ? (ushort)0 : tap;
    }

    private static bool TryEncodeTapHold(VialTapDance dance, bool modern, out ushort keycode)
    {
        keycode = 0;
        if (dance.DoubleTap != 0 || dance.TapHold != 0) return false;
        if (dance.Hold == 0)
        {
            keycode = dance.Tap;
            return true;
        }

        if (dance.Tap > 0xe7 || dance.Tap == 1) return false;
        int layer = dance.Hold - MomentaryBase(modern);
        if (layer is >= 0 and < 16)
        {
            keycode = (ushort)(0x4000 | (layer << 8) | dance.Tap);
            return true;
        }

        int mods = ModifierMask(dance.Hold);
        if ((mods & 0xf) == 0 || dance.Tap < 2) return false;
        keycode = (ushort)(ModTapBase(modern) | (mods << 8) | dance.Tap);
        return true;
    }

    private static VialTapDance PrepareNativeConversion(VialTapDance dance)
    {
        int mods = ModifierMask(dance.Hold);
        int mask = mods & 0xf;
        // Vial's packed modifier chords are weak mods, which are cleared by the next key press.
        bool mixedSides = mask == 0 && HasPackedModifier(dance.Hold) && PhysicalModifierMask(dance.Hold & 0xff) != 0;
        if (mixedSides || (mask != 0 && !BitOperations.IsPow2(mask)))
            throw new InvalidOperationException("複数の修飾キーを長押しする既存の設定は、この組み合わせのままタップダンスに変換できません。");
        return mask == 0 ? dance : dance with { Hold = ModifierCode(mods) };
    }

    private static int ModifierMask(ushort keycode)
    {
        if (!HasPackedModifier(keycode)) return PhysicalModifierMask(keycode);
        int prefix = keycode >> 8;
        int lowByte = keycode & 0xff;
        if (lowByte == 0) return prefix;

        int modifier = PhysicalModifierMask(lowByte);
        return modifier != 0 && ((modifier ^ prefix) & 0x10) == 0 ? modifier | prefix : 0;
    }

    private static bool HasPackedModifier(ushort code) => code <= 0x1fff && (code & 0x0f00) != 0;

    private static int PhysicalModifierMask(int code) => code is >= 0xe0 and <= 0xe7
        ? (1 << (code & 3)) | ((code & 4) << 2) : 0;

    private static ushort ModifierCode(int mods)
    {
        int mask = mods & 0xf;
        return BitOperations.IsPow2(mask)
            ? (ushort)(0xe0 + BitOperations.TrailingZeroCount(mask) + ((mods & 0x10) == 0 ? 0 : 4))
            : (ushort)(mods << 8);
    }

    private static int MomentaryBase(bool modern) => modern ? 0x5220 : 0x5100;
    private static int ModTapBase(bool modern) => modern ? 0x2000 : 0x6000;
    private static bool IsTapHoldRange(ushort keycode, bool modern) =>
        (keycode & 0xf000) == 0x4000 || (keycode & 0xe000) == ModTapBase(modern);

    private static int Slot(ushort keycode, VialTapDance[] definitions)
    {
        int slot = keycode - VialTapDance.KeycodeBase;
        return (uint)slot < definitions.Length ? slot : -1;
    }

    private static ushort SlotCode(int slot) => (ushort)(VialTapDance.KeycodeBase + slot);
    private static bool IsTapDanceCode(ushort code) => (code & 0xff00) == VialTapDance.KeycodeBase;
    private static bool HasOtherActions(VialTapDance dance) => dance.Hold != 0 || dance.DoubleTap != 0 || dance.TapHold != 0;

    private static ushort ReadAction(VialTapDance dance, TapDanceAction action) => action switch
    {
        TapDanceAction.Tap => dance.Tap,
        TapDanceAction.Hold => dance.Hold,
        TapDanceAction.DoubleTap => dance.DoubleTap,
        TapDanceAction.TapHold => dance.TapHold,
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    private static VialTapDance WithAction(VialTapDance dance, TapDanceAction action, ushort code) => action switch
    {
        TapDanceAction.Tap => dance with { Tap = code },
        TapDanceAction.Hold => dance with { Hold = code },
        TapDanceAction.DoubleTap => dance with { DoubleTap = code },
        TapDanceAction.TapHold => dance with { TapHold = code },
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };
}
