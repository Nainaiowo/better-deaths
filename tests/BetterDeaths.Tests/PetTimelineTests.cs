namespace BetterDeaths.Tests;

public sealed class PetTimelineTests
{
    [Theory]
    [InlineData(31, 8230, 17206)] // Queen's Roller Dash deals damage
    [InlineData(31, 3666, 2891)]
    [InlineData(26, 1401, 25845)]
    [InlineData(27, 13159, 36999)]
    [InlineData(30, 8313, 25775)]
    [InlineData(43, 14439, 44999)]
    [InlineData(19, 0, 823)] // chocobo on a non-pet job
    public void LandedPetDamageUsesTheActualHitAndOnlyTheLocalOwner(uint job, uint npc, uint action)
    {
        var history = new GcdTimelineHistory();
        history.SetContext(10, 1, job);
        var hit = new GcdPetAction(40, [], [new(50, [0x4C5])], Name: "My pet");
        history.FinishPet(11, npc, action, 1, 5, hit);
        history.FinishPet(10, npc, action, 1, 5, hit, classifiedPet: false);
        var events = new GcdEvent[4];
        Assert.Equal(0, history.CopyTo(events));
        history.FinishPet(10, npc, action, 1, 5, hit, 7);
        history.FinishPet(10, npc, action, 1, 5, hit, 7);
        history.Finish(10, action, false, 1, 7, 5);
        Assert.Equal(2, history.CopyTo(events));
        Assert.True(events[0].InRaidBuffs);
        Assert.Same(hit, events[0].Pet);
        Assert.False(events[1].InRaidBuffs);
        Assert.Null(events[1].Pet);
    }

    [Theory]
    [InlineData(24, 10349, 25863, false)]
    [InlineData(33, 6565, 7441, false)]
    [InlineData(28, 1398, 802, true)]
    public void PetHealingCanGlowGreenWithoutClaimingRaidDamage(uint job, uint npc, uint action, bool classifiedPet)
    {
        var history = new GcdTimelineHistory();
        history.SetContext(10, 1, job);
        var heal = new GcdPetAction(40, [0x312], [], Name: "Summon", Healing: true, BoostedHealing: true);
        history.FinishPet(10, npc, action, 1, 4, heal, classifiedPet: classifiedPet);
        var events = new GcdEvent[4];
        Assert.Equal(1, history.CopyTo(events));
        Assert.False(events[0].InRaidBuffs);
        Assert.True(events[0].InHealingBuffs);
        Assert.Contains("Heal or shield", heal.Tooltip(action, "Heal", _ => ""));
        if (job != 33) return;
        history.FinishPet(10, npc, action, 1.1, 4, new(40, [0x312], [new(50, [])]), classifiedPet: false);
        Assert.Equal(1, history.CopyTo(events));
        Assert.True(events[0].InRaidBuffs);
        Assert.True(events[0].InHealingBuffs);
    }

    [Fact]
    public void PetRegensAndFixedHpBarriersUseTheirOwnHealingRules()
    {
        Assert.True(GcdHealingRules.IsHealingEffect(828, ActionEffectKind.ApplyStatusEffectTarget, 237));
        Assert.True(GcdHealingRules.IsHealingEffect(16517, ActionEffectKind.ApplyStatusEffectTarget, 1868));
        Assert.False(GcdHealingRules.IsHealingEffect(25841, ActionEffectKind.ApplyStatusEffectTarget, 2702));
        Assert.True(GcdHealingRules.CasterIncreases(238, 827, true));
        Assert.False(GcdHealingRules.CasterIncreases(238, 823, false));
    }

    [Fact]
    public void SummonArtworkPreservesThePetMoveNameAndUnnamedPetAutosRemainVisible()
    {
        var hit = new GcdPetAction(40, [], [new(50, [])]);
        var use = new GcdEvent(25852, false, 1, 1, GcdOutcome.Confirmed, Pet: hit);
        var meta = use.Metadata((id, _) => id == 25852 ? ("Inferno", 405u, false, false) :
            ("Summon Ifrit II", 2772u, false, false));
        Assert.Equal(("Inferno", 2772u, false, false), meta);
        var auto = use with { Id = 45186 };
        Assert.Equal(("Auto-attack", 101u, false, false), auto.Metadata((_, _) => ("", 405u, false, true)));
        Assert.True((auto with { Pet = null }).Metadata((_, _) => ("", 405u, false, true)).Auto);
    }
}
