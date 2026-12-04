using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Bastion.Shell;

// Services, Processes and Event Log of a connection (owner point 11, as Mac ConnectionTools.swift; C ABI 93). Read-only: the
// core runs fixed scripts over SSH (systemctl/ps/journalctl on Linux, BusyBox ps on Alpine, PowerShell on Windows). An SSH
// connection reads its own host; an RDP connection with "management via SSH" on reads the same host over SSH. Opened from
// the connection's right-click menu (and from the connection page through OpenSystemViewAsync).
public sealed partial class MainWindow
{
    private static readonly TimeSpan EventLogPollInterval = TimeSpan.FromSeconds(5);
    private const int MaxEventLines = 2000;
    private SysViewClient? _sysView;
    private DispatcherTimer? _sysViewTimer;

    internal static readonly (string Id, string Label)[] SystemViews = [("services", "Services"), ("processes", "Processes"), ("eventlog", "Event Log")];

    private void AddSystemViewEntries(List<MenuFlyoutItemBase> menu, TreeItem item)
    {
        if (item.Connection is not { HasTools: true }) return;
        var tools = new MenuFlyoutSubItem { Text = "Tools" };
        AutomationProperties.SetAutomationId(tools, "ConnectionTools");
        foreach (var (id, label) in SystemViews) tools.Items.Add(ExtraEntry(label + "…", "terminal", (_, _) => _ = OpenSystemViewAsync(item, id)));
        menu.Add(tools);
    }

    /// <summary>Sign in (or use the login the user gives), trust the host key once verified, then show the view as a page.</summary>
    internal async Task OpenSystemViewAsync(TreeItem item, string view)
    {
        if (_modal is not null || item.Connection is not { } c) return;
        var label = SystemViews.FirstOrDefault(v => v.Id == view).Label ?? view;
        // W23: the connection's own or inherited login opens the view without asking; the sheet comes back only when it
        // fails. A1-NW-01: a login saved for another connection on the host is selected in the sheet and used on Open.
        var logins = await SavedLoginsAsync(_library, c.Id, passwordsOnly: false);
        // RDP management over SSH with its own SSH user (rdp.ssh_user): only logins for that user may sign in on their own.
        string? sshUser = null;
        if (c.Protocol == "rdp")
        {
            try { sshUser = _library.PropertyValues(c.Id).FirstOrDefault(v => v.Key == "rdp.ssh_user")?.Effective?.Trim(); }
            catch (BastionException) { }
            if (!string.IsNullOrEmpty(sshUser))
                logins = logins.Where(l => string.Equals(l.Credential.Username, sshUser, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        var login = new ConnectForm(c.Username, logins.Count > 0 ? logins[0].Credential : null);
        login.OfferLogins(logins);
        string? trusted = null;
        try
        {
            // B9: the tool signs in as the terminal connect does (ConnectAsync): a saved auto-use login, else the login
            // that worked this run, else an imported host's key files; with none of these the first try uses the agent.
            // The core lends an open terminal's signed-in session before dialling, so a connected host never asks. The
            // sheet shows only when that sign-in is refused.
            // RDP: only a login for the named SSH user (rdp.ssh_user) may sign in over SSH unasked; with none, the RDP
            // login is never sent there and the sheet asks (security review L1).
            var isRdp = c.Protocol == "rdp";
            var unasked = (!isRdp || !string.IsNullOrEmpty(sshUser)) && MayUseUnasked(c.Id, logins);
            // The agent signs in as the SSH user: rdp.ssh_user for an RDP host (never the RDP user, maybe DOMAIN\user).
            var agentUser = isRdp ? sshUser : c.Username;
            var agentFirst = false;
            // An RDP host's tools sign in over SSH: its RDP login is never sent there.
            // The agent needs a user name: with none the core refuses ("a username is required") and the sheet must ask
            // (V13-REGR-LEFTOVERS A6), so the silent try is made only when the connection names a user.
            var hasUser = !string.IsNullOrWhiteSpace(agentUser);
            // Signs in without the sheet only with a login it may use: an unasked one, this run's, an imported key, or the
            // agent. Anything else (an offered login, no user name) opens the sheet first; an offered one is never used
            // unasked (A1-NW-01).
            var silent = unasked;
            if (!unasked && c.Protocol == "rdp") silent = agentFirst = hasUser;
            else if (!unasked)
            {
                if (LastLogin(c.Id) is { } last) { login.Prefill(last.User, last.Kind, last.Secret, last.KeyPath); silent = true; }
                else if (logins.Count == 0 && ImportedKeyFile(c) is { } key) { login.Prefill(c.Username ?? "", SshLoginKind.KeyFile, null, key); silent = true; }
                else silent = agentFirst = hasUser;
            }
            var ask = !silent;
            var sheetShown = false;
            while (true)
            {
                if (ask && !await ShowModal($"{label} on {item.Name}", login.Body, primary: "Open", cancel: "Cancel",
                        caption: c.Protocol == "rdp" ? "Management via SSH" : c.Host, validate: login.Validate, focus: login.FirstField)) return;
                if (ask) sheetShown = true;
                ask = true;
                var (user, kind, secret, keyPath, sessions, library, fp) = (login.UserName, login.Kind, login.Secret, login.KeyPath, Sessions, _library, trusted);
                if (agentFirst) (user, kind, secret, keyPath) = (agentUser ?? "", SshLoginKind.Agent, null, null);
                if (kind == SshLoginKind.Vault) sessions.SetCredentials(OpenCredentials());
                SysViewOpenResult result;
                try { result = await Task.Run(() => SysViewClient.Open(sessions, library, c.Id, view, user, kind, secret, keyPath, fp)); }
                catch (BastionException ex) when (agentFirst && SysViewLogin.SilentTryMayAsk(ConnectOutcome.Failed, ex.Message)) { agentFirst = false; continue; }
                catch (BastionException ex) { await ShowModal($"Could not open {label}", CodedErrorText("APP", ex.Message), primary: "OK", cancel: null); return; }
                if (_windowClosed) { result.View?.Dispose(); return; }
                if (result.View is { } v)
                {
                    ShowSystemView(item.Name, view, label, v);
                    if (!agentFirst && login.ChosenLogin is { } used) await OfferToKeepLoginAsync(item, c.Id, used.Login);
                    return;
                }
                switch (result.Outcome)
                {
                    case ConnectOutcome.HostKeyUnknown when result.Fingerprint is { } f:
                        if (!await ShowModal(HostKeyPrompt.Title(), HostKeyPrompt.Body(c.Host, f, false), primary: "Trust and open", cancel: "Cancel", focusCancel: true)) return;
                        trusted = f;
                        // Consent to a host key is not consent to a credential (security review M1): a newly trusted
                        // host gets the sheet unless the user already chose the login in it this time.
                        ask = !sheetShown;
                        if (ask) agentFirst = false;
                        continue;
                    case var o when agentFirst && SysViewLogin.SilentTryMayAsk(o, result.Error):
                        // The silent agent try was refused or the agent failed: now the sheet asks.
                        agentFirst = false;
                        continue;
                    case ConnectOutcome.AuthFailed:
                        await ShowModal("Authentication failed", ErrorText("Check the user name and the password or key, then try again."), primary: "OK", cancel: null);
                        continue;
                    default:
                        await ShowModal($"Could not open {label}", CodedErrorText("APP", result.Error ?? "The connection failed."), primary: "OK", cancel: null);
                        return;
                }
            }
        }
        finally { login.ClearSecrets(); }
    }

    /// <summary>The first key file of an imported OpenSSH host, as ConnectAsync uses it; null when it has none here.</summary>
    private string? ImportedKeyFile(ConnectionDto c)
    {
        if (!c.Imported) return null;
        try { return Sessions.IdentityFiles(_library, c.Id).FirstOrDefault(); }
        catch (BastionException) { return null; } // the sheet asks as before
    }

    /// <summary>The core's text for a view whose connection is gone (core-ffi sysview::SESSION_CLOSED).</summary>
    private const string SysViewClosedText = "Session closed. Reopen this view to connect again.";

    private void CloseSystemView()
    {
        _sysViewTimer?.Stop();
        _sysViewTimer = null;
        var v = _sysView;
        _sysView = null;
        if (v is not null) _ = Task.Run(v.Dispose);
    }

    private void ShowSystemView(string host, string view, string label, SysViewClient client)
    {
        CloseSystemView();
        _sysView = client;
        _pageKind = "sysview";
        var table = new SysViewTable(view, label, (glyph, title, line) => SheetEmptyState(glyph, title, line));
        var log = new ComboBox { ItemsSource = new[] { "System", "Application", "Setup", "Security" }, SelectedIndex = 0, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(log, "Log");
        var os = "";
        var busy = false;

        async Task Load(bool reset)
        {
            if (busy || _sysView != client) return;
            busy = true;
            var logName = log.SelectedItem as string;
            try
            {
                var (info, fetched) = await Task.Run(() =>
                {
                    var i = client.Info();
                    IReadOnlyList<object> got = view switch
                    {
                        "services" => client.Services().Cast<object>().ToList(),
                        "processes" => client.Processes().Cast<object>().ToList(),
                        _ => client.Tail(i.Os == "windows" ? logName : null, null).Cast<object>().ToList(),
                    };
                    return (i, got);
                });
                if (_sysView != client) return;
                os = info.Os == "windows" ? "Windows" : "Linux";
                log.Visibility = view == "eventlog" && info.Os == "windows" ? Visibility.Visible : Visibility.Collapsed;
                table.SetData(fetched, append: view == "eventlog" && !reset, MaxEventLines, os);
            }
            catch (BastionException ex) when (ex.Message.Contains(SysViewClosedText, StringComparison.Ordinal))
            {
                // B9 review: the connection is gone (its terminal closed or reconnected): stop polling and say so.
                _sysViewTimer?.Stop();
                table.ShowFailure(SysViewClosedText);
            }
            catch (BastionException ex) { table.ShowFailure(ex.Message); }
            finally { busy = false; }
        }

        log.SelectionChanged += (_, _) => _ = Load(reset: true);
        var refresh = new Button { Content = "Refresh" }.Quiet("GlyphRefresh", "Refresh now");
        AutomationProperties.SetName(refresh, "Refresh");
        refresh.VerticalAlignment = VerticalAlignment.Center;
        refresh.Click += (_, _) => _ = Load(reset: view != "eventlog");
        table.AddToBar(log, refresh);
        ShowPage(null, $"{label} · {host}", table.Root, fill: true);
        _ = Load(reset: true);
        if (view != "eventlog") return;
        _sysViewTimer = new DispatcherTimer { Interval = EventLogPollInterval };
        _sysViewTimer.Tick += (_, _) =>
        {
            if (_pageKind != "sysview" || PageHost.Visibility != Visibility.Visible) { CloseSystemView(); return; }
            _ = Load(reset: false);
        };
        _sysViewTimer.Start();
    }
}
