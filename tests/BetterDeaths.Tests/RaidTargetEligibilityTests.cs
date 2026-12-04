namespace BetterDeaths.DamageParsing;

public sealed class RaidTargetEligibilityTests
{
    [Theory]
    [InlineData(1238u, 17828u, 105.0)]
    [InlineData(1238u, 17827u, 210.0)]
    [InlineData(1238u, 0u, 210.0)]
    [InlineData(1u, 17828u, 210.0)]
    [InlineData(0u, 17828u, 210.0)]
    public void RaidTargetScopePreservesRawHitsAndAttributesOnlyEligibleDamage(uint territory, uint targetBase, double expected)
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var dealer = new DamageActorIdentity(0x10000001, "Dealer", 0, "", true, 34);
        var buffer = new DamageActorIdentity(0x10000002, "Provider", 0, "", true, 20);
        var boss = new DamageActorIdentity(0x40000001, "Target", 0, "", false, 0) { BaseId = 17819 };
        var extra = boss with { EntityId = 0x40000002, BaseId = targetBase };
        var module = new DamageParsingModule();
        module.ObserveStatus(new DamageStatusApplication(dealer, buffer, 0x4A1, "Brotherhood", 0, 0, "",
            now, 20, false, false, false));
        module.SetCombatActive(true, now, territory);
        module.Process(new DamageActionPacket(1, now.AddSeconds(1), 1, dealer, 100, "Action",
            [new DamageActionTarget(0, boss, [new DamageActionEffect(0, 3, 0, 0, 0, 0, 105)]),
             new DamageActionTarget(1, extra, [new DamageActionEffect(0, 3, 0, 0, 0, 0, 105)])]),
            allowAutomaticEncounterStart: false);

        var live = Assert.IsType<DamageEncounterSnapshot>(module.GetCurrentEncounter(now.AddSeconds(2)));
        var input = Assert.IsType<DamageParsingModule.DetachedEncounter>(module.DetachEncounter(now.AddSeconds(3),"Test"));
        var ended = DamageParsingModule.CompleteDetachedEncounter(input);
        foreach (var snap in new[] { live, ended })
        {
            var source = Assert.Single(snap.Sources, s => s.Source.EntityId == dealer.EntityId);
            var provider = Assert.Single(snap.Sources, s => s.Source.EntityId == buffer.EntityId);
            Assert.Equal(210.0, source.ObservedMeterDamage);
            Assert.Equal(210.0, source.EffectiveMeterDamage);
            Assert.Equal(expected, source.LandedDamage);
            Assert.Equal(expected / 21, provider.RaidBuffDamageGiven, 8);
            Assert.Equal(expected / 21, source.ExternalBuffDamageReceived, 8);
            Assert.Equal(expected, source.RaidAdjustedDamage + provider.RaidAdjustedDamage, 8);
            Assert.Equal(expected, source.EffectiveMeterRaidAdjustedDamage + provider.EffectiveMeterRaidAdjustedDamage, 8);
        }
        Assert.Equal(2, ended.Events.Count(e => e.Outcome == DamageEventOutcome.Damage));
        Assert.Equal(2, ended.Diagnostics.Targets.Count);
    }
}
