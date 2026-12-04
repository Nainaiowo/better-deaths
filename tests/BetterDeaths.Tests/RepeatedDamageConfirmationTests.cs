namespace BetterDeaths.DamageParsing;

public sealed class RepeatedDamageConfirmationTests
{
    private static readonly DateTime Start = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DamageActorIdentity Player = new(0x10000001, "Player", 0, "", true, 23)
    {
        IsPartyMember = true,
    };
    private static readonly DamageActorIdentity Enemy = new(0x40000001, "Enemy", 0, "", false, 0);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyConfirmedTargetEntriesGetRaidCredit(bool resultsArriveFirst)
    {
        var module = new DamageParsingModule();
        module.SetCombatActive(true, Start);
        var packet = CreateTripleStrike();
        if (!resultsArriveFirst) module.Process(packet);

        var third = Confirmation(2, 100, 9670);
        module.ObserveEffectResult(third with { Target = Player });
        module.ObserveEffectResult(third);
        module.ObserveEffectResult(third with { SeenAtUtc = third.SeenAtUtc.AddMilliseconds(10) });
        module.ObserveEffectResult(third with { RelatedTargetIndex = 9 });
        module.ObserveEffectResult(Confirmation(0, 200, 9560));
        if (resultsArriveFirst) module.Process(packet);

        var hits = module.EndEncounter(Start.AddSeconds(3), "End")!.Events.OrderBy(e => e.TargetIndex).ToArray();
        Assert.Equal(new double[] { 110, 0, 330 }, hits.Select(e => e.RawRaidAmount));
        Assert.Equal(new double[] { 110, 220, 330 }, hits.Select(e => e.RawMeterAmount));
    }

    [Fact]
    public void OlderUnindexedResultsConsumeOneStrikeAtATime()
    {
        var module = new DamageParsingModule();
        module.SetCombatActive(true, Start);
        module.Process(CreateTripleStrike());
        var first = Confirmation(null, 100, 9890);
        module.ObserveEffectResult(first);
        module.ObserveEffectResult(first);
        module.ObserveEffectResult(Confirmation(null, 200, 9670));

        var hits = module.EndEncounter(Start.AddSeconds(3), "End")!.Events.OrderBy(e => e.TargetIndex).ToArray();
        Assert.Equal(new double[] { 110, 220, 0 }, hits.Select(e => e.RawRaidAmount));
        Assert.Equal(new double[] { 110, 220, 330 }, hits.Select(e => e.RawMeterAmount));
    }

    [Fact]
    public void EffectsInTheSameTargetEntryStillShareOneResult()
    {
        var module = new DamageParsingModule();
        module.SetCombatActive(true, Start);
        var packet = CreateTripleStrike();
        var entry = packet.Targets[0] with
        {
            Effects = [new(0, 3, 0, 0, 0, 0, 110), new(1, 3, 0, 0, 0, 0, 220)],
        };
        module.Process(packet with { Targets = [entry] });
        module.ObserveEffectResult(Confirmation(0, 100, 9670));

        var hits = module.EndEncounter(Start.AddSeconds(3), "End")!.Events;
        Assert.Equal(new double[] { 110, 220 }, hits.Select(e => e.RawRaidAmount));
    }

    private static DamageEffectResult Confirmation(byte? index, int delayMs, uint hp) =>
        new(Start.AddSeconds(1).AddMilliseconds(delayMs), 50, Enemy, new(hp, 0, 10000))
        {
            RelatedTargetIndex = index,
        };

    private static DamageActionPacket CreateTripleStrike() =>
        new(1, Start.AddSeconds(1), 50, Player, 7409, "Refulgent Arrow",
            new uint[] { 110, 220, 330 }.Select((amount, index) =>
                new DamageActionTarget(index, Enemy, [new(0, 3, 0, 0, 0, 0, amount)])
                {
                    TargetHp = new(10000, 0, 10000),
                }).ToArray())
        {
            HasDamageConfirmations = true,
        };
}
