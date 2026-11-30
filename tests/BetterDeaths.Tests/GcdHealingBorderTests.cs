namespace BetterDeaths.Tests;

public sealed class GcdHealingBorderTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(true, false)]
    [InlineData(false, true)] [InlineData(true, true)]
    public void AssizeSupportsAllFourBorderCombinations(bool raidBuff, bool minne)
    {
        var enemy = new GcdTargetImpact();
        var ally = new GcdTargetImpact();
        enemy.Read(3571, ActionEffectKind.Damage, 21000);
        ally.Read(3571, ActionEffectKind.Heal, 14000);
        var gold = enemy.Gold(raidBuff) || ally.Gold(raidBuff);
        var green = enemy.Green(false, false) || ally.Green(false, minne && GcdHealingRules.RecipientIncreases(1202, 100));
        var h = new GcdTimelineHistory();
        h.SetContext(5, 1, 24);
        h.Finish(5, 3571, false, 1, 1, 1, inRaidBuffs: gold, inHealingBuffs: green);
        var events = new GcdEvent[1];
        Assert.Equal(1, h.CopyTo(events));
        var slots = new GcdStripSlot[1];
        Assert.Equal(1, GcdHistoryStrip.Layout(events, slots, (_, _) => ("Assize", 1u, true, false), 100, 30, 24, 5));
        Assert.Equal((raidBuff, minne), (slots[0].InRaidBuffs, slots[0].InHealingBuffs));
        Assert.False(ally.Gold(true));
        Assert.False(enemy.Green(true, true));
    }

    [Fact]
    public void ShieldReadsKrasisOnlyOnItsOwnRecipient()
    {
        var patient = new GcdTargetImpact();
        var bystander = new GcdTargetImpact();
        patient.Read(24291, ActionEffectKind.ApplyStatusEffectTarget, 2607);
        bystander.Read(24291, ActionEffectKind.StatusNoEffect, 2607);
        var krasis = GcdHealingRules.RecipientIncreases(2622, 100);
        Assert.True(patient.Green(false, krasis));
        Assert.False(patient.Green(false, false) || bystander.Green(false, krasis));
        Assert.False(patient.Gold(true));
    }

    [Fact]
    public void SourceSideHealDoesNotBorrowTheStruckTargetsBuff()
    {
        var hit = new GcdTargetImpact();
        hit.Read(7384, ActionEffectKind.Damage, 500);
        hit.Read(7384, ActionEffectKind.Heal, 300, flags: 0x80);
        Assert.True(hit.Gold(true));
        Assert.False(hit.Green(false, true));
        Assert.True(hit.Green(false, true, onSource: true));
    }

    [Theory]
    [InlineData(1872, 135, true, true)] [InlineData(1872, 3571, false, false)]
    [InlineData(317, 185, true, true)] [InlineData(1875, 3583, false, false)]
    [InlineData(791, 186, true, true)] [InlineData(1896, 3583, false, true)] [InlineData(1896, 37015, true, false)]
    [InlineData(1892, 3595, true, true)] [InlineData(815, 3610, true, true)] [InlineData(815, 3594, true, false)]
    [InlineData(3898, 24291, true, true)] [InlineData(3898, 24296, false, false)] [InlineData(3899, 24291, true, false)]
    [InlineData(2611, 24318, true, true)] [InlineData(2611, 24296, false, false)]
    [InlineData(2610, 28119, false, true)] [InlineData(2610, 24285, false, false)]
    public void OutgoingBoostsRespectSpellAndActionRestrictions(uint status, uint action, bool spell, bool expected) =>
        Assert.Equal(expected, GcdHealingRules.CasterIncreases(status, action, spell));

    [Theory]
    [InlineData(1202, true)] [InlineData(2622, true)] [InlineData(2621, true)] [InlineData(2620, false)]
    [InlineData(2617, false)] [InlineData(2710, true)] [InlineData(3888, true)] [InlineData(1912, true)]
    [InlineData(102, true)] [InlineData(2707, true)] [InlineData(1873, false)] [InlineData(3899, false)]
    public void OnlyTheReceivedHealingEffectCounts(uint status, bool expected) =>
        Assert.Equal(expected, GcdHealingRules.RecipientIncreases(status, 100));

    [Theory]
    [InlineData(7432, 1218, true)] [InlineData(137, 158, true)]
    [InlineData(185, 297, true)] [InlineData(3585, 297, false)]
    [InlineData(3595, 835, true)] [InlineData(25874, 2718, false)]
    [InlineData(24305, 2612, true)] [InlineData(24302, 2620, true)] [InlineData(24317, 2622, false)]
    public void PotencyShieldsAndRegensAreNotTheSameAsCopiesOrSetup(uint action, ushort status, bool expected)
    {
        var target = new GcdTargetImpact();
        target.Read(action, ActionEffectKind.ApplyStatusEffectTarget, status);
        Assert.Equal(expected, target.Green(false, true));
        Assert.False(target.Gold(true));
    }

    [Theory]
    [InlineData(140)] [InlineData(25867)] [InlineData(206)] [InlineData(167)]
    public void FixedRecoveryAndDrainDoNotReceiveHealingPotencyBorder(uint action) =>
        Assert.False(GcdHealingRules.IsHealingEffect(action, ActionEffectKind.Heal, 20000));

    [Theory]
    [InlineData(true, false, true, true)] [InlineData(false, true, true, true)]
    [InlineData(true, false, false, false)] [InlineData(false, false, true, false)]
    public void PneumaJoinsTheRealHealToTheGoldSpellOnlyWhenBoosted(bool caster, bool patient, bool healed, bool expected)
    {
        var h = new GcdTimelineHistory();
        var events = new GcdEvent[2];
        h.SetContext(5, 1, 40);
        h.Finish(5, 24318, false, 1, 1, 1, inRaidBuffs: true, splitHeal: caster);
        Assert.Equal(1, h.CopyTo(events));
        Assert.False(events[0].InHealingBuffs);
        h.Finish(5, 27524, false, 1.58, 2, 2, inHealingBuffs: patient, splitHeal: healed);
        Assert.Equal(1, h.CopyTo(events));
        Assert.Equal((true, expected), (events[0].InRaidBuffs, events[0].InHealingBuffs));
    }

    [Fact]
    public void UnrelatedSplitOrInterruptedCastDoesNotRecolorAnEarlierPress()
    {
        var h = new GcdTimelineHistory();
        h.SetContext(5, 1, 40);
        h.Finish(5, 24318, false, 1, 1, 1, splitHeal: true);
        h.Finish(6, 27524, false, 1.5, 2, 2, inHealingBuffs: true, splitHeal: true);
        h.Finish(5, 27524, false, 5, 3, 3, splitHeal: true);
        h.Finish(5, 24318, false, 10, 4, 4, interrupted: true, inRaidBuffs: true, inHealingBuffs: true);
        var events = new GcdEvent[4];
        Assert.Equal(3, h.CopyTo(events));
        Assert.All(events, e => Assert.False(e.InHealingBuffs || e.InRaidBuffs));
    }
}
