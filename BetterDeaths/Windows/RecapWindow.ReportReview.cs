using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterDeaths.WtfDig;
using Dalamud.Bindings.ImGui;
using Lumina.Excel.Sheets;

namespace BetterDeaths.Windows;

public sealed partial class RecapWindow
{
    private readonly FflogsClient reviewImportClient;
    private readonly System.Net.Http.HttpClient fflogsHttp;
    private readonly FflogsAccount fflogsAccount;
    private CancellationTokenSource reviewImportCancellation = new();
    private string reportReviewInput = string.Empty;
    private string reportReviewMessage = string.Empty;
    private FflogsReportInput? pendingReportLink;
    private int? previousReportFightId;
    private int? loadingFightId;
    private string? reviewSelectionAtRequest;
    private FflogsReportSummary? reviewReport;
    private FflogsFight? reviewFight;
    private Task<FflogsReportSummary>? reportSummaryRequest;
    private Task<PullDeathSnapshot>? reviewPullRequest;
    private PullDeathSnapshot? importedReview;
    private RecordedPullSummary? importedReviewSummary;

    private void DrawReportReviewImport()
    {
        PollReportReview();
        if (!ImGui.CollapsingHeader("Import FFLogs report##ReviewImport")) return;
        if (!fflogsAccount.Connected)
        {
            DrawMutedWrappedText("Connect your FFLogs account in Options → Allow FFLogs imports.");
            return;
        }
        bool busy = reportSummaryRequest is not null || reviewPullRequest is not null;
        ImGui.BeginDisabled(busy);
        ImGui.SetNextItemWidth(MathF.Min(460, ImGui.GetContentRegionAvail().X));
        var enter = ImGui.InputTextWithHint("##DeathReviewReport", "FFLogs report link or code", ref reportReviewInput, 512,
            ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.GetWindowContentRegionMax().X -
            (ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X) > GetThemedActionButtonWidth("Load report") + 12)
            ImGui.SameLine();
        var load = DrawThemedActionButton("Load report", "LoadDeathReviewReport");
        if (!busy && (load || enter))
        {
            reviewSelectionAtRequest = recapReviewSelection.PullKey;
            pendingReportLink = FflogsClient.ParseReportInput(reportReviewInput);
            previousReportFightId = pendingReportLink?.Code == reviewReport?.Code ? reviewFight?.Id : null;
            reviewReport = null;
            reviewFight = null;
            if (pendingReportLink is null) reportReviewMessage = "Enter a report link or its 16-character code.";
            else
            {
                reportReviewMessage = "Loading report…";
                reportSummaryRequest = reviewImportClient.FetchReportSummaryAsync(pendingReportLink.Code, reviewImportCancellation.Token);
            }
        }
        ImGui.EndDisabled();
        if (reviewReport is { } report && report.Fights.Count > 0)
        {
            string Label(FflogsFight f) => $"Pull {f.Id} · {f.Name} · {FormatCombatTimer((float)(f.DurationMs / 1000))}";
            ImGui.SetNextItemWidth(MathF.Min(460, ImGui.GetContentRegionAvail().X));
            if (ImGui.BeginCombo("##DeathReviewFight", reviewFight is null ? "Choose a pull" : Label(reviewFight)))
            {
                foreach (var fight in report.Fights)
                    if (ImGui.Selectable(Label(fight), fight.Id == reviewFight?.Id))
                    {
                        reviewSelectionAtRequest = recapReviewSelection.PullKey;
                        SelectReportReviewFight(report, fight);
                    }
                ImGui.EndCombo();
            }
            if (reviewFight is { } selected && WtfDigAnalyzerCatalog.IsDancingMad(selected))
            {
                if (ImGui.GetWindowContentRegionMax().X - (ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X) >
                    GetThemedActionButtonWidth("Open in WTF.DIG") + 12) ImGui.SameLine();
                if (DrawThemedActionButton("Open in WTF.DIG", "AnalyzeDeathReviewPull"))
                {
                    wtfDigAnalyzer.SetInput($"https://www.fflogs.com/reports/{report.Code}?fight={selected.Id}");
                    wtfDigAnalyzer.Load();
                    currentMainPage = MainPage.Analyzer;
                }
            }
        }
        if (reportReviewMessage.Length > 0) DrawMutedWrappedText(reportReviewMessage);
        ImGui.Separator();
    }

    private void SelectReportReviewFight(FflogsReportSummary report, FflogsFight fight, bool reload = false)
    {
        reviewFight = fight;
        if (reviewPullRequest is not null)
        {
            reportReviewMessage = $"Loading pull {fight.Id}…";
            return;
        }
        if (!reload && importedReviewSummary is { } cached && cached.PullGroupId == $"fflogs:{report.Code}" && cached.PullNumber == fight.Id)
        {
            OpenImportedReview(cached);
            reportReviewMessage = $"{cached.Reason} · {cached.DeathCount} deaths.";
            return;
        }
        BeginReviewPull(report, fight);
    }

    private void OpenImportedReview(RecordedPullSummary summary)
    {
        if (recapReviewSelection.PullKey is not null && recapReviewSelection.PullKey != reviewSelectionAtRequest) return;
        var key = BuildRecordedPullKey(summary);
        if (recapReviewSelection.PullKey != key)
        {
            recapReviewSelection.PullKey = key;
            recapReviewSelection.DeathSeenAtTicks = null;
            recapReviewSelection.DeathMemberKeyHash = null;
        }
        SelectReplayPull(key);
        recordedPullDutyFilter = AllRecordedPullDuties;
    }

    private void BeginReviewPull(FflogsReportSummary report, FflogsFight fight)
    {
        var actions = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
        var statuses = Plugin.DataManager.GetExcelSheet<Status>();
        var actionCache = new Dictionary<uint, FflogsDeathReview.ActionInfo>();
        var statusCache = new Dictionary<uint, uint>();
        FflogsDeathReview.ActionInfo Action(uint id)
        {
            if (actionCache.TryGetValue(id, out var info)) return info;
            var row = actions.GetRowOrDefault(id);
            var damageType = row?.AttackType.RowId ?? 0;
            return actionCache[id] = new(row?.Icon ?? 0, damageType is > 0 and <= (uint)DamageType.LimitBreak ?
                (DamageType)damageType : DamageType.Unknown, row?.CastType ?? 0, row?.EffectRange ?? 0,
                row?.XAxisModifier ?? 0, row?.Range ?? 0, row?.TargetArea == true);
        }
        uint Icon(uint id) => statusCache.TryGetValue(id, out var icon) ? icon : statusCache[id] = statuses.GetRowOrDefault(id)?.Icon ?? 0;
        loadingFightId = fight.Id;
        reportReviewMessage = $"Reconstructing pull {fight.Id}…";
        var token = reviewImportCancellation.Token;
        reviewPullRequest = Task.Run(() => FflogsDeathReview.Load(reviewImportClient, report, fight, Action, Icon, token), token);
    }

    private void PollReportReview()
    {
        try
        {
            if (reportSummaryRequest is { IsCompleted: true } reportTask)
            {
                reportSummaryRequest = null;
                reviewReport = reportTask.GetAwaiter().GetResult();
                reviewFight = FflogsClient.GetReviewFight(reviewReport, pendingReportLink!, previousReportFightId);
                if (reviewFight is not null)
                    SelectReportReviewFight(reviewReport, reviewFight, reload: true);
                else reportReviewMessage = reviewReport.Fights.Count == 0 ? "This report has no pulls." :
                    "The linked pull was not found. Choose another pull.";
            }
            if (reviewPullRequest is not { IsCompleted: true } pullTask) return;
            reviewPullRequest = null;
            if (reviewFight is { } latest && reviewReport is { } report && latest.Id != loadingFightId)
            {
                _ = pullTask.Exception;
                SelectReportReviewFight(report, latest);
                return;
            }
            var pull = pullTask.GetAwaiter().GetResult();
            importedReview = pull;
            importedReviewSummary = new(pull.CapturedAtUtc, pull.Reason, pull.TerritoryId, pull.TerritoryName, pull.PullElapsedSeconds, pull.Deaths.Count)
            { PullNumber = pull.PullNumber, PullGroupId = pull.PullGroupId };
            OpenImportedReview(importedReviewSummary);
            reportReviewMessage = $"{pull.Reason} · {pull.Deaths.Count} deaths.";
        }
        catch (Exception ex)
        {
            reportReviewMessage = $"Import failed. {ex.Message}";
        }
    }
}
