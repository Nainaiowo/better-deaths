using System;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Tasks;
using BetterDeaths.WtfDig;
using Dalamud.Bindings.ImGui;

namespace BetterDeaths.Windows;

public sealed partial class RecapWindow
{
    private Task? fflogsSignIn;
    private string? fflogsIdDraft;
    private string fflogsSignInMessage = "";
    private const string FflogsClientsUrl = "https://www.fflogs.com/api/clients";

    private void ClearAccountImports()
    {
        reviewImportCancellation.Cancel();
        reviewImportCancellation.Dispose();
        reviewImportCancellation = new();
        reportSummaryRequest = null;
        reviewPullRequest = null;
        reviewReport = null;
        reviewFight = null;
        importedReview = null;
        importedReviewSummary = null;
        reportReviewMessage = "";
        if (wtfDigAnalyzer.Snapshot().Source == WtfDigAnalyzerSource.Fflogs) wtfDigAnalyzer.SetSource(WtfDigAnalyzerSource.LocalPull);
        damageParity.Cancel();
        damageParity.ClearResult();
    }

    private void DrawFflogsImportSettings()
    {
        DrawSettingsGroupHeader("Allow FFLogs imports", "Connect your own FFLogs account to import pulls for Review and the analyzer.");
        var allow = configuration.AllowFflogsImports;
        if (DrawThemedCheckbox("Enable FFLogs imports", ref allow))
        {
            configuration.AllowFflogsImports = allow;
            fflogsAccount.Configure(allow, configuration.FflogsPublicClientId);
            ClearAccountImports();
            plugin.SaveConfiguration();
            fflogsSignInMessage = "";
        }
        if (!allow) return;
        var connected = fflogsAccount.Connected;
        if (ImGui.CollapsingHeader(connected ? "Setup instructions##FFLogsConnected" : "Setup instructions##FFLogsNew",
                connected ? ImGuiTreeNodeFlags.None : ImGuiTreeNodeFlags.DefaultOpen))
            DrawFflogsSetupGuide();

        var id = fflogsIdDraft ?? configuration.FflogsPublicClientId;
        if (ImGui.InputText("Public Client ID", ref id, 128)) fflogsIdDraft = id;
        if (ImGui.IsItemDeactivatedAfterEdit() && id.Trim() != configuration.FflogsPublicClientId)
        {
            configuration.FflogsPublicClientId = id.Trim();
            fflogsAccount.Configure(true, configuration.FflogsPublicClientId);
            ClearAccountImports();
            plugin.SaveConfiguration();
            fflogsSignInMessage = "";
        }
        if (fflogsSignIn is { IsCompleted: true } finished)
        {
            fflogsSignIn = null;
            try { finished.GetAwaiter().GetResult(); fflogsSignInMessage = ""; }
            catch (OperationCanceledException) { fflogsSignInMessage = "Sign-in canceled or expired."; }
            catch (SocketException) { fflogsSignInMessage = "The local sign-in port is busy. Close the other FFLogs sign-in and retry."; }
            catch (Exception ex) { fflogsSignInMessage = ex.Message; }
        }
        if (fflogsAccount.Connected)
        {
            if (ImGui.SmallButton("Disconnect##Fflogs")) { fflogsAccount.Disconnect(); ClearAccountImports(); fflogsSignInMessage = ""; }
            else { ImGui.SameLine(); ImGui.TextUnformatted("Connected"); }
        }
        else
        {
            ImGui.BeginDisabled(id.Length == 0 || fflogsSignIn is not null);
            if (ImGui.SmallButton("Sign in to FFLogs")) fflogsSignIn = fflogsAccount.ConnectAsync();
            ImGui.EndDisabled();
            if (fflogsSignIn is not null) DrawMutedWrappedText("Waiting for FFLogs in your browser…");
        }
        if (fflogsSignInMessage.Length > 0) DrawMutedWrappedText(fflogsSignInMessage);
    }

    private void DrawFflogsSetupGuide()
    {
        ImGui.TextWrapped("1. Copy the redirect URL below. Open the FFLogs API clients page and sign in to your FFLogs account.");
        ImGui.TextWrapped(FflogsAccount.Callback);
        if (ImGui.SmallButton("Copy redirect URL##Fflogs")) ImGui.SetClipboardText(FflogsAccount.Callback);
        const string openClients = "Open FFLogs API clients";
        var style = ImGui.GetStyle();
        if (ImGui.GetWindowContentRegionMax().X - (ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X) >=
            style.ItemSpacing.X + ImGui.CalcTextSize(openClients).X + 2 * style.FramePadding.X)
            ImGui.SameLine();
        if (ImGui.SmallButton(openClients))
        {
            try { Process.Start(new ProcessStartInfo(FflogsClientsUrl) { UseShellExecute = true }); }
            catch (Exception) { fflogsSignInMessage = $"Open {FflogsClientsUrl} in your browser."; }
        }
        ImGui.TextWrapped("2. On FFLogs, choose Create Client. Enter Better Deaths as the name and paste the copied URL into Redirect URLs.");
        ImGui.TextWrapped("3. Check Public Client, then click Create. In your client list, copy the Client ID for Better Deaths. Keep any Client Secret private.");
        ImGui.TextWrapped("4. Paste the Client ID into Public Client ID below. Click Sign in to FFLogs and approve access in your browser. When the browser says Connected, close that tab and return to the game.");
        ImGui.Spacing();
    }
}
