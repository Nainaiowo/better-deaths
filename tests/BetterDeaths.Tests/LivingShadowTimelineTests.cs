namespace BetterDeaths.Tests;

public sealed class LivingShadowTimelineTests
{
    private const uint Player = 10, Pet = 40, Boss = 50, Add = 51;

    [Fact]
    public void OnlyTheLocalDarkKnightsShadowAppearsAndItsSequenceCannotAcknowledgeAPlayerWeave()
    {
        var h = new GcdTimelineHistory();
        var shadow = new GcdPetAction(Pet, [0x312], [new(Boss, [])]);
        h.SetContext(Player, 1, 32);
        h.ObserveCast(Player, 36932, .2, 1.2);
        h.FinishPet(Player + 1, 8229, 36933, 1.3, 11, shadow);
        h.FinishPet(Player, 1, 36933, 1.3, 11, shadow);
        h.FinishPet(Player, 8229, 36932, 1.3, 11, shadow); // player's Disesteem
        h.FinishPet(Player, 8229, 36933, 1.3, 11, shadow, 7);
        Assert.False(h.TryFindUse(7, 1.3, out _));
        h.Finish(Player, 36932, false, 1.4, 7, 11);
        Assert.True(h.TryFindUse(7, 1.4, out var playerUse));
        Assert.Null(playerUse.Pet);
        Assert.Equal(1, playerUse.Start, 5);

        var events = new GcdEvent[8];
        var count = h.CopyTo(events);
        Assert.Equal(2, count);
        var slots = new GcdStripSlot[8];
        Assert.Equal(2, GcdHistoryStrip.Layout(events.AsSpan(0, count), slots,
            (id, _) => ("Disesteem", id, false, false), 200, 32, 20, 0));
        Assert.Equal(36932u, slots[0].Icon);
        Assert.Equal(36932u, slots[1].Icon);
        Assert.Equal(20, slots[0].Size);
        Assert.Equal(32, slots[1].Size);
        Assert.True(slots[0].InRaidBuffs);
        Assert.False(slots[1].InRaidBuffs);
        Assert.False(slots[0].Weave);
        h.SetContext(Player, 1, 37);
        h.FinishPet(Player, 8229, 36933, 2, 12, shadow);
        Assert.Equal(0, h.CopyTo(events));
    }

    [Fact]
    public void BuffsBelongToEachStrikeAndOnlyLandedTargetsCanSupplyADebuff()
    {
        var h = new GcdTimelineHistory();
        h.SetContext(Player, 1, 32);
        h.FinishPet(Player, 8229, 17904, 1, 10, new(Pet, [], [new(Boss, [])]));
        h.FinishPet(Player, 8229, 38512, 3, 11, new(Pet, [0x312], []));
        h.FinishPet(Player, 8229, 25881, 6, 12, new(Pet, [0x31], [new(Boss, [])], Name: "Living Shadow"));
        h.FinishPet(Player, 8229, 25881, 6, 12, new(Pet, [0x31], [new(Add, [0xF09])]));
        h.FinishPet(Player, 8229, 25881, 6.1, 12, new(Pet, [0x312], [new(Boss, [0x4C5]), new(Add, [])]));
        h.FinishPet(Player, 8229, 17908, 8, 13, new(Pet, [0x312], [new(Boss, [])]));
        h.FinishPet(Player, 8229, 17909, 10, 14, new(Pet, [0x8A9], [new(Boss, [])]));

        var events = new GcdEvent[8];
        Assert.Equal(5, h.CopyTo(events));
        Assert.Equal(new[] { false, false, true, true, false }, events[..5].Select(e => e.InRaidBuffs));
        Assert.Contains("Movement", events[1].Pet!.Tooltip(38512, "Shadowstride", id => id.ToString()));
        var aoe = events[2].Pet!;
        Assert.Equal(2, aoe.Targets.Length);
        Assert.Equal("Shadowbringer (Living Shadow)\nMedicated\nDokumori (1/2 targets)",
            aoe.Tooltip(25881, "Shadowbringer", id => id == 0x31 ? "Medicated" : "Dokumori"));
        Assert.False(events[3].InPersonalBuffs);
        Assert.Contains("Buff data incomplete", new GcdPetAction(Pet, null, [new(Boss, [])])
            .Tooltip(17909, "Bloodspiller", id => id.ToString()));
    }

    [Fact]
    public void MissingTargetDataCanBeCompletedByTheSamePetUse()
    {
        var h = new GcdTimelineHistory();
        h.SetContext(Player, 1, 32);
        var partial = new GcdPetAction(Pet, null, [], TargetsComplete: false);
        h.FinishPet(Player, 8229, 17904, 1, 0, partial, 7);
        Assert.Contains("Damage data unavailable", partial.Tooltip(17904, "Abyssal Drain", id => id.ToString()));
        h.FinishPet(Player, 8229, 17904, 1.1, 0, new(Pet, [0x756], [new(Boss, [])]), 7);
        var events = new GcdEvent[2];
        Assert.Equal(1, h.CopyTo(events));
        Assert.True(events[0].InRaidBuffs);
        Assert.True(events[0].Pet!.TargetsComplete);
        Assert.Equal(1, events[0].Start);
    }
}
