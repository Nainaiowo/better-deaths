namespace BetterDeaths;

public sealed class DamageMeterColumnPolicyTests
{
    [Fact]
    public void NormalizeRemovesDuplicatesAndUnknownValuesWithoutChangingOrder()
    {
        var normalized = DamageMeterColumnPolicy.Normalize(
        [
            DamageMeterColumn.PlayerName,
            DamageMeterColumn.TotalDamage,
            DamageMeterColumn.PlayerName,
            (DamageMeterColumn)999,
            DamageMeterColumn.DamagePerSecond,
        ]);

        Assert.Equal(
        [
            DamageMeterColumn.PlayerName,
            DamageMeterColumn.TotalDamage,
            DamageMeterColumn.DamagePerSecond,
        ], normalized);
    }

    [Fact]
    public void NormalizeRestoresDefaultsWhenNoUsableColumnsRemain()
    {
        var normalized = DamageMeterColumnPolicy.Normalize([(DamageMeterColumn)999]);

        Assert.Equal(DamageMeterColumnPolicy.CreateDefault(), normalized);
    }

    [Fact]
    public void NormalizeRemovesTheLegacyRankColumnWithoutRenumberingSavedColumns()
    {
        var normalized = DamageMeterColumnPolicy.Normalize(
        [
            (DamageMeterColumn)0,
            DamageMeterColumn.JobIcon,
            DamageMeterColumn.PlayerName,
            DamageMeterColumn.DamagePerSecond,
        ]);

        Assert.Equal(
        [
            DamageMeterColumn.PlayerName,
            DamageMeterColumn.DamagePerSecond,
        ], normalized);
        Assert.Equal(1, (int)DamageMeterColumn.JobIcon);
        Assert.Equal(2, (int)DamageMeterColumn.PlayerName);
        Assert.Equal(4, (int)DamageMeterColumn.DamagePerSecond);
        Assert.Equal(16, (int)DamageMeterColumn.EncounterDamagePerSecond);
    }

    [Fact]
    public void NormalizeMigratesDuplicateEncounterDpsWithoutChangingOtherColumns()
    {
        Assert.Equal(
            [DamageMeterColumn.PlayerName, DamageMeterColumn.DamagePerSecond, DamageMeterColumn.TotalDamage],
            DamageMeterColumnPolicy.Normalize(
                [DamageMeterColumn.PlayerName, DamageMeterColumn.EncounterDamagePerSecond,
                 DamageMeterColumn.TotalDamage, DamageMeterColumn.DamagePerSecond]));
    }

    [Fact]
    public void MoveReordersAnExistingColumn()
    {
        var columns = new List<DamageMeterColumn>
        {
            DamageMeterColumn.PlayerName,
            DamageMeterColumn.TotalDamage,
            DamageMeterColumn.DamagePerSecond,
        };

        var changed = DamageMeterColumnPolicy.Move(
            columns,
            DamageMeterColumn.DamagePerSecond,
            DamageMeterColumn.PlayerName);

        Assert.True(changed);
        Assert.Equal(
        [
            DamageMeterColumn.DamagePerSecond,
            DamageMeterColumn.PlayerName,
            DamageMeterColumn.TotalDamage,
        ], columns);
    }

    [Fact]
    public void MovingAColumnForwardUsesTheTargetSlot()
    {
        List<DamageMeterColumn> columns =
        [
            DamageMeterColumn.DamagePerSecond,
            DamageMeterColumn.PlayerName,
            DamageMeterColumn.TotalDamage,
        ];

        var changed = DamageMeterColumnPolicy.Move(
            columns,
            DamageMeterColumn.DamagePerSecond,
            DamageMeterColumn.TotalDamage);

        Assert.True(changed);
        Assert.Equal(
        [
            DamageMeterColumn.PlayerName,
            DamageMeterColumn.TotalDamage,
            DamageMeterColumn.DamagePerSecond,
        ], columns);
    }

    [Fact]
    public void PlaceBeforeAddsAnInactiveColumnAtTheDropTarget()
    {
        List<DamageMeterColumn> columns =
        [
            DamageMeterColumn.PlayerName,
            DamageMeterColumn.TotalDamage,
        ];

        var changed = DamageMeterColumnPolicy.PlaceBefore(
            columns,
            DamageMeterColumn.CriticalHitPercent,
            DamageMeterColumn.TotalDamage);

        Assert.True(changed);
        Assert.Equal(
        [
            DamageMeterColumn.PlayerName,
            DamageMeterColumn.CriticalHitPercent,
            DamageMeterColumn.TotalDamage,
        ], columns);
    }

    [Fact]
    public void LeftAndRightHalvesInsertBeforeAndAfterRatherThanSwapSlots()
    {
        List<DamageMeterColumn> columns = [DamageMeterColumn.PlayerName, DamageMeterColumn.TotalDamage,
            DamageMeterColumn.DamagePerSecond, DamageMeterColumn.HitCount];
        Assert.True(DamageMeterColumnPolicy.PlaceBefore(columns, DamageMeterColumn.PlayerName, DamageMeterColumn.DamagePerSecond));
        Assert.Equal([DamageMeterColumn.TotalDamage, DamageMeterColumn.PlayerName, DamageMeterColumn.DamagePerSecond, DamageMeterColumn.HitCount], columns);
        Assert.True(DamageMeterColumnPolicy.PlaceAfter(columns, DamageMeterColumn.PlayerName, DamageMeterColumn.DamagePerSecond));
        Assert.Equal([DamageMeterColumn.TotalDamage, DamageMeterColumn.DamagePerSecond, DamageMeterColumn.PlayerName, DamageMeterColumn.HitCount], columns);
    }

    [Fact]
    public void ExistingAndAvailableColumnsCanReachTheFarRightOrTheAppendArea()
    {
        var columns = DamageMeterColumnPolicy.CreateDefault();
        Assert.True(DamageMeterColumnPolicy.PlaceAfter(columns, DamageMeterColumn.PlayerName, DamageMeterColumn.DamagePercent));
        Assert.Equal(DamageMeterColumn.PlayerName, columns[^1]);
        Assert.True(DamageMeterColumnPolicy.PlaceAfter(columns, DamageMeterColumn.HitCount, DamageMeterColumn.PlayerName));
        Assert.Equal(DamageMeterColumn.HitCount, columns[^1]);
        Assert.True(DamageMeterColumnPolicy.PlaceBefore(columns, DamageMeterColumn.CriticalHitPercent, null));
        Assert.Equal(DamageMeterColumn.CriticalHitPercent, columns[^1]);
        Assert.True(DamageMeterColumnPolicy.PlaceBefore(columns, DamageMeterColumn.TotalDamage, null));
        Assert.Equal(DamageMeterColumn.TotalDamage, columns[^1]);
        Assert.False(DamageMeterColumnPolicy.PlaceBefore(columns, DamageMeterColumn.TotalDamage, null));
        Assert.Equal(columns.Count, columns.Distinct().Count());
    }

    [Theory]
    [InlineData(DamageMeterColumn.NeutralDamagePerSecond)]
    [InlineData(DamageMeterColumn.AdjustedDamagePerSecond)]
    [InlineData(DamageMeterColumn.JobIcon)]
    [InlineData((DamageMeterColumn)999)]
    public void AfterAndAppendTargetsCannotEnableDisabledOrUnknownColumns(DamageMeterColumn invalid)
    {
        var columns = DamageMeterColumnPolicy.CreateDefault();
        var original = columns.ToArray();
        Assert.False(DamageMeterColumnPolicy.PlaceAfter(columns, invalid, DamageMeterColumn.PlayerName));
        Assert.False(DamageMeterColumnPolicy.PlaceAfter(columns, DamageMeterColumn.PlayerName, invalid));
        Assert.False(DamageMeterColumnPolicy.PlaceBefore(columns, invalid, null));
        Assert.Equal(original, columns);
    }

    [Fact]
    public void DefaultsShowRaidDpsBesidePersonalDps()
    {
        Assert.Equal(
            [DamageMeterColumn.PlayerName, DamageMeterColumn.TotalDamage,
             DamageMeterColumn.DamagePerSecond, DamageMeterColumn.RaidDamagePerSecond, DamageMeterColumn.DamagePercent],
            DamageMeterColumnPolicy.CreateDefault());
    }

    [Fact]
    public void UpgradingAddsRaidDpsOnlyToTheOldDefaultAndHonorsLaterOptOut()
    {
        DamageMeterColumn[] oldDefault = [DamageMeterColumn.PlayerName, DamageMeterColumn.TotalDamage,
            DamageMeterColumn.DamagePerSecond, DamageMeterColumn.DamagePercent];
        DamageMeterColumn[] reordered = [DamageMeterColumn.DamagePercent, DamageMeterColumn.TotalDamage,
            DamageMeterColumn.DamagePerSecond, DamageMeterColumn.PlayerName];

        Assert.Equal(DamageMeterColumnPolicy.CreateDefault(), DamageMeterColumnPolicy.NormalizeSaved(oldDefault, 6));
        Assert.Equal(reordered, DamageMeterColumnPolicy.NormalizeSaved(reordered, 6));
        Assert.Equal(oldDefault, DamageMeterColumnPolicy.NormalizeSaved(oldDefault, 7));
    }

    [Fact]
    public void SavedLayoutsCanAddMoveAndRemoveRaidDps()
    {
        var dps = DamageMeterColumn.DamagePerSecond;
        var rdps = DamageMeterColumn.RaidDamagePerSecond;
        var columns = DamageMeterColumnPolicy.Normalize([DamageMeterColumn.PlayerName, dps]);
        Assert.True(DamageMeterColumnPolicy.PlaceAfter(columns, rdps, dps));
        Assert.Equal([DamageMeterColumn.PlayerName, dps, rdps], DamageMeterColumnPolicy.Normalize(columns));
        Assert.True(DamageMeterColumnPolicy.Move(columns, rdps, dps));
        Assert.Equal([DamageMeterColumn.PlayerName, rdps, dps], DamageMeterColumnPolicy.Normalize(columns));
        Assert.True(columns.Remove(rdps));
        Assert.Equal([DamageMeterColumn.PlayerName, dps], DamageMeterColumnPolicy.Normalize(columns));
    }

    [Fact]
    public void LegacyIconAndNameMergeAtTheirFirstPositionWithoutReorderingOtherColumns()
    {
        Assert.Equal(
            [DamageMeterColumn.TotalDamage, DamageMeterColumn.PlayerName, DamageMeterColumn.DamagePerSecond],
            DamageMeterColumnPolicy.Normalize(
                [DamageMeterColumn.TotalDamage, DamageMeterColumn.JobIcon,
                 DamageMeterColumn.DamagePerSecond, DamageMeterColumn.PlayerName]));
        Assert.Equal(
            [DamageMeterColumn.PlayerName, DamageMeterColumn.TotalDamage, DamageMeterColumn.DamagePerSecond],
            DamageMeterColumnPolicy.Normalize(
                [DamageMeterColumn.PlayerName, DamageMeterColumn.TotalDamage,
                 DamageMeterColumn.JobIcon, DamageMeterColumn.DamagePerSecond]));
        Assert.Equal([DamageMeterColumn.PlayerName],
            DamageMeterColumnPolicy.Normalize([DamageMeterColumn.JobIcon]));
    }

    [Theory]
    [InlineData(DamageMeterColumn.NeutralDamagePerSecond)]
    [InlineData(DamageMeterColumn.AdjustedDamagePerSecond)]
    public void DisabledMetricsLeaveActiveColumnsAndCannotBeDraggedBack(DamageMeterColumn column)
    {
        Assert.DoesNotContain(column, DamageMeterColumnPolicy.AvailableColumns);
        Assert.Contains(DamageMeterColumn.DamagePerSecond, DamageMeterColumnPolicy.AvailableColumns);
        Assert.Contains(DamageMeterColumn.RaidDamagePerSecond, DamageMeterColumnPolicy.AvailableColumns);
        Assert.False(DamageMeterColumnPolicy.IsEnabled(column));
        Assert.Equal([DamageMeterColumn.PlayerName, DamageMeterColumn.DamagePerSecond],
            DamageMeterColumnPolicy.Normalize([DamageMeterColumn.PlayerName, column, DamageMeterColumn.DamagePerSecond]));
        Assert.Equal(DamageMeterColumnPolicy.CreateDefault(), DamageMeterColumnPolicy.Normalize([column]));

        List<DamageMeterColumn> columns = [DamageMeterColumn.PlayerName, DamageMeterColumn.TotalDamage];
        Assert.False(DamageMeterColumnPolicy.PlaceBefore(columns, column, DamageMeterColumn.PlayerName));
        Assert.Equal([DamageMeterColumn.PlayerName, DamageMeterColumn.TotalDamage], columns);

        columns.Insert(1, column);
        var original = columns.ToArray();
        Assert.False(DamageMeterColumnPolicy.Move(columns, column, DamageMeterColumn.PlayerName));
        Assert.False(DamageMeterColumnPolicy.Move(columns, DamageMeterColumn.PlayerName, column));
        Assert.False(DamageMeterColumnPolicy.PlaceBefore(columns, DamageMeterColumn.HitCount, column));
        Assert.Equal(original, columns);
    }

    [Theory]
    [InlineData(DamageMeterColumn.JobIcon)]
    [InlineData(DamageMeterColumn.EncounterDamagePerSecond)]
    [InlineData((DamageMeterColumn)0)]
    [InlineData((DamageMeterColumn)999)]
    public void LegacyAndUnknownPayloadsCannotBeAdded(DamageMeterColumn column)
    {
        List<DamageMeterColumn> columns = [DamageMeterColumn.PlayerName, DamageMeterColumn.TotalDamage];
        Assert.False(DamageMeterColumnPolicy.IsEnabled(column));
        Assert.False(DamageMeterColumnPolicy.PlaceBefore(columns, column, DamageMeterColumn.PlayerName));
        Assert.Equal([DamageMeterColumn.PlayerName, DamageMeterColumn.TotalDamage], columns);
    }

    [Fact]
    public void NormalizationAlwaysReturnsEnabledUniqueColumnsAndIsIdempotent()
    {
        var normalized = DamageMeterColumnPolicy.Normalize(Enum.GetValues<DamageMeterColumn>());
        Assert.All(normalized, column => Assert.True(DamageMeterColumnPolicy.IsEnabled(column)));
        Assert.Equal(normalized.Count, normalized.Distinct().Count());
        Assert.Equal(normalized, DamageMeterColumnPolicy.Normalize(normalized));
        Assert.Equal(DamageMeterColumnPolicy.CreateDefault(), DamageMeterColumnPolicy.Normalize(null));
        Assert.Equal(DamageMeterColumnPolicy.CreateDefault(), DamageMeterColumnPolicy.Normalize([]));
    }
}
