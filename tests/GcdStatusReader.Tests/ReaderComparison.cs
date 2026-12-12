using System.Runtime.CompilerServices;
using System.Reflection;
using Dalamud.Game.ClientState.Statuses;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Xunit;
using Xunit.Abstractions;

namespace BetterDeaths.Tests;

public sealed unsafe class ReaderComparison
{
    private const uint Player = 101, Other = 102, Job = 30;
    private readonly ITestOutputHelper output;

    public ReaderComparison(ITestOutputHelper output)
    {
        this.output = output;
        // This standalone test host has no game loop. Register its synchronous fixture thread
        // the same way Dalamud registers the framework thread before reading status lists.
        typeof(Dalamud.Utility.ThreadSafety).GetMethod("MarkMainThread", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, null);
    }

    // The same StatusList constructor and indexer used by BattleChara.StatusList, on fixture memory.
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern StatusList OldList(void* manager);

    private static void OldRead(GcdBuffHistory h, StatusManager* m, Character* actor, bool enemy, double now)
    {
        var statuses = OldList(m);
        for (var i = 0; i < statuses.Length; i++)
        {
            var s = statuses[i];
            if (s == null || s.StatusId == 0) continue;
            h.Observe(new(s.StatusId, enemy), now, s.RemainingTime);
            if (enemy || actor->EntityId == Player)
                h.ObservePersonal(Job, s.StatusId, enemy, s.SourceId == Player, now, s.RemainingTime);
        }
    }

    private static void Put(StatusManager* m, int slot, ushort id, float seconds, uint source)
    {
        ref var s = ref m->Status[slot];
        s.StatusId = id;
        s.RemainingTime = seconds;
        s.SourceObject.Id = (1UL << 32) | source;
    }

    private static List<GcdBuffSpan> Spans(GcdBuffHistory history)
    {
        List<GcdBuffSpan> result = [];
        history.CopyTo(result);
        return result;
    }

    [Fact]
    public void TinctureFallbackReadsOnlyPositiveTimeOnTheActualCasterAndFindsTheApplyingItem()
    {
        Character actor = default, other = default;
        StatusManager m = default;
        m.Owner = &actor;
        m.NumValidStatuses = 1;
        Put(&m, 0, GcdBuff.Medicated, 0.001f, Player);
        Assert.Equal(.001f, GcdStatusReader.TinctureSeconds(&m, &actor));
        Assert.Equal(0f, GcdStatusReader.TinctureSeconds(&m, &other));
        Put(&m, 1, GcdBuff.Medicated, 10, Player); // outside the valid slots
        foreach (var left in new[] { 0f, -1f, float.NaN, float.PositiveInfinity })
        {
            Put(&m, 0, GcdBuff.Medicated, left, Player);
            Assert.Equal(0f, GcdStatusReader.TinctureSeconds(&m, &actor));
        }
        ActionEffectHandler.Effect e = default;
        e.Value = GcdBuff.Medicated;
        e.Type = (byte)ActionEffectKind.StatusNoEffect;
        Assert.False(GcdStatusReader.AppliesTincture([e]));
        e.Type = (byte)ActionEffectKind.ApplyStatusEffectTarget;
        Assert.True(GcdStatusReader.AppliesTincture([e]));
        e.Value = 0x30; // food
        Assert.False(GcdStatusReader.AppliesTincture([e]));
    }

    [Fact]
    public void LivingShadowReadsOnlyActiveBuffsOnTheCorrectActorAndTargetSide()
    {
        Character shadow = default, other = default;
        StatusManager manager = default;
        manager.Owner = &shadow;
        manager.NumValidStatuses = 7;
        Put(&manager, 0, 0x312, 2, Other);
        Put(&manager, 1, 0x312, 2, Other);
        Put(&manager, 2, 0xF09, 3, Other);
        Put(&manager, 3, 0x756, 0, Other);
        Put(&manager, 4, 0x31, 10, Player);
        Put(&manager, 5, 0x30, 100, Player); // food
        Put(&manager, 6, 0x8D, float.NaN, Other);
        Put(&manager, 7, 0x4C5, 20, Other); // stale slot
        Assert.Equal(new uint[] { 0x312, 0x31 }, GcdStatusReader.ReadPetBuffs(&manager, &shadow, false));
        Assert.Equal(new uint[] { 0xF09 }, GcdStatusReader.ReadPetBuffs(&manager, &shadow, true));
        Assert.Null(GcdStatusReader.ReadPetBuffs(&manager, &other, false));

        ActionEffectHandler.Effect effect = default;
        effect.Type = (byte)ActionEffectKind.Damage;
        Assert.False(GcdStatusReader.ReadPetImpact(17904, [effect]).Damage);
        effect.Value = 17;
        effect.Param4 = 0x80;
        Assert.False(GcdStatusReader.ReadPetImpact(17904, [effect]).Damage);
        effect.Param4 = 0;
        Assert.True(GcdStatusReader.ReadPetImpact(17904, [effect]).Damage);
    }

    private static List<GcdBurstWindow> Bands(GcdBuffHistory history, double now, bool cyan)
    {
        List<GcdBurstWindow> result = [];
        GcdBurstWindow.Collect(Spans(history), result, now, 10, cyan);
        return result;
    }

    [Fact]
    public void SameSamplesGiveIdenticalSpansAndBandsAtEveryTick()
    {
        GcdBuffHistory old = new(), direct = new();
        Character actor = default;
        StatusManager manager = default;
        manager.Owner = &actor;
        for (var tick = 0; tick <= 6; tick++)
        {
            var now = tick * .15;
            old.BeginSample();
            direct.BeginSample();
            for (var a = 0; a < 3; a++)
            {
                var enemy = a == 2;
                actor.EntityId = Player + (uint)a;
                manager.Status.Clear();
                manager.NumValidStatuses = 4;
                Put(&manager, 0, 497, float.NaN, Player);
                Put(&manager, 4, 0x756, 30, Player); // stale, outside count
                if (a == 0 && tick == 1) Put(&manager, 1, 497, .125f, Player);
                if (a == 1)
                {
                    Put(&manager, 1, 497, 10, Player); // never count personal buffs on a teammate
                    if (tick is 1 or 2) Put(&manager, 3, 0x756, 10, Other);
                }
                if (enemy)
                {
                    if (tick is >= 2 and <= 4)
                        Put(&manager, 1, 0xF09, tick == 4 ? .125f : 2, Other);
                    Put(&manager, 2, 3906, 5, tick is 3 or 4 ? Player : Other);
                }
                OldRead(old, &manager, &actor, enemy, now);
                GcdStatusReader.Observe(direct, &manager, &actor, Job, Player, enemy, now);
            }
            old.CompleteSample(now);
            direct.CompleteSample(now);
            Assert.Equal(Spans(old), Spans(direct));
            foreach (var cyan in new[] { false, true })
                Assert.Equal(Bands(old, now, cyan), Bands(direct, now, cyan));
        }
        Assert.Equal(new GcdBurstWindow(.15, 4 * .15 + .125), Assert.Single(Bands(direct, .9, false)));
        Assert.Equal(new[] { new GcdBurstWindow(.15, .15 + .125), new(3 * .15, 5 * .15) },
            Bands(direct, .9, true));
    }

    [Fact]
    public void BuffRefreshOnPreviouslyTargetedBossDoesNotSplitOrExtendTheWrongWindow()
    {
        GcdBuffHistory old = new(), direct = new();
        Character bossA = default, bossB = default;
        bossA.EntityId = 201;
        bossB.EntityId = 202;
        StatusManager a = default, b = default;
        a.Owner = &bossA;
        b.Owner = &bossB;
        for (int tick = 0; tick < 5; tick++)
        {
            var now = tick * .15;
            old.BeginSample();
            direct.BeginSample();
            // The target collector supplies B first after the switch, followed by still-in-combat A.
            if (tick > 0)
            {
                b.NumValidStatuses = 1;
                Put(&b, 0, 3906, 15, Other);
                ReadBoth(&b, &bossB, now);
            }
            a.NumValidStatuses = tick < 3 ? (byte)2 : (byte)0;
            Put(&a, 0, 0xF09, tick == 0 ? .25f : 10, Other);
            Put(&a, 1, 3906, tick == 0 ? .25f : 10, Player);
            ReadBoth(&a, &bossA, now);
            old.CompleteSample(now);
            direct.CompleteSample(now);
            Assert.Equal(Spans(old), Spans(direct));
            foreach (var cyan in new[] { false, true })
            {
                var bands = Bands(direct, now, cyan);
                Assert.Equal(Bands(old, now, cyan), bands);
                Assert.Equal(new GcdBurstWindow(0, tick switch { 0 => .25, < 3 => now + 10, _ => 3 * .15 }),
                    Assert.Single(bands));
            }
        }

        void ReadBoth(StatusManager* manager, Character* owner, double now)
        {
            OldRead(old, manager, owner, true, now);
            GcdStatusReader.Observe(direct, manager, owner, Job, Player, true, now);
        }
    }

    [Fact]
    public void UnreadableOrWrongOwnerIsIgnoredAndCountCannotOverrunSlots()
    {
        GcdBuffHistory h = new();
        Character actor = default, wrong = default;
        StatusManager manager = default;
        manager.Owner = &wrong;
        manager.NumValidStatuses = byte.MaxValue;
        Put(&manager, manager.Status.Length - 1, 0x756, 1, Other);
        h.BeginSample();
        GcdStatusReader.Observe(h, null, &actor, Job, Player, false, 0);
        GcdStatusReader.Observe(h, &manager, null, Job, Player, false, 0);
        GcdStatusReader.Observe(h, &manager, &actor, Job, Player, false, 0);
        h.CompleteSample(0);
        Assert.Empty(Spans(h));
        manager.Owner = &actor;
        h.BeginSample();
        GcdStatusReader.Observe(h, &manager, &actor, Job, Player, false, .15);
        h.CompleteSample(.15);
        Assert.Single(Spans(h));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(9, 16)]
    [InlineData(9, 32)]
    public void CompareSteadyStateManagedAllocations(int actors, byte slots)
    {
        const int scans = 10000;
        var before = Measure(false);
        var after = Measure(true);
        output.WriteLine($"{actors} actors x {slots} slots: {before / (double)scans:N1} -> {after / (double)scans:N1} managed bytes/scan ({scans:N0} scans per reader)");
        Assert.True(before > after);
        Assert.Equal(0L, after);

        long Measure(bool direct)
        {
            GcdBuffHistory h = new();
            Character actor = default;
            StatusManager m = default;
            m.Owner = &actor;
            m.NumValidStatuses = slots;
            for (var s = 0; s < slots; s++)
                Put(&m, s, (ushort)((s % 4) switch { 0 => 497, 1 => 0x756, 2 => 3906, _ => 123 }), 15, Player);
            long start = 0;
            for (var i = -2048; i < scans; i++)
            {
                if (i == 0) start = GC.GetAllocatedBytesForCurrentThread();
                var now = (i + 2048) * .15;
                h.BeginSample();
                for (var a = 0; a < actors; a++)
                {
                    actor.EntityId = Player + (uint)a;
                    var enemy = a == 8;
                    if (direct) GcdStatusReader.Observe(h, &m, &actor, Job, Player, enemy, now);
                    else OldRead(h, &m, &actor, enemy, now);
                }
                h.CompleteSample(now);
            }
            return GC.GetAllocatedBytesForCurrentThread() - start;
        }
    }
}
