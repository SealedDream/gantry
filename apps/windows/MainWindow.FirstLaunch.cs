using Bastion.Shell.Interop;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Bastion.Shell;

// 1.1 first launch: name the library file, pick where it lives and how it is protected, or open one made earlier.
// Laid out like the Mac's (StartFirstLaunchPane.swift) and the start window: product and actions on the left, the form
// centred on the right with a 72 px trailing label column, the actions pinned under it, then the footer.
public sealed partial class MainWindow
{
    private const double FirstLaunchLabelWidth = 72;
    /// <summary>The Mac's form column (StartWindow.rightContent).</summary>
    private const double FirstLaunchContentWidth = 340;
    /// <summary>The form column plus the right half's side padding.</summary>
    private const double FirstLaunchRightMin = 340 + 2 * 32;

    private FrameworkElement FirstLaunchPanel(App app)
    {
        UseSavedTheme();
        var name = new TextBox { Text = LibraryFile.DefaultName };
        AutomationProperties.SetName(name, "Library name");
        AutomationProperties.SetAutomationId(name, "FirstLaunchName");
        var folder = LibraryFile.DefaultFolder;
        var folderText = Ui.Text(FriendlyPath(folder), "BodyTextStyle");
        folderText.TextTrimming = TextTrimming.CharacterEllipsis;
        folderText.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(folderText, folder);
        var choose = new Button { Content = "Choose…" };
        AutomationProperties.SetName(choose, "Choose folder");
        var osLogin = new RadioButton { Content = "With my Windows login", GroupName = "FirstLaunchProtect", IsChecked = true };
        var withPassword = new RadioButton { Content = "With a password", GroupName = "FirstLaunchProtect" };
        AutomationProperties.SetAutomationId(osLogin, "FirstLaunchOsLogin");
        AutomationProperties.SetAutomationId(withPassword, "FirstLaunchPassword");
        var password = new PasswordBox { PlaceholderText = "8+ characters" };
        AutomationProperties.SetName(password, "Library password");
        var confirm = new PasswordBox { PlaceholderText = "Confirm password" };
        AutomationProperties.SetName(confirm, "Confirm library password");
        var note = Ui.Text("", "CaptionSecondaryTextStyle");
        note.TextWrapping = TextWrapping.Wrap;
        var error = Ui.Text("", "BodyTextStyle");
        error.TextWrapping = TextWrapping.Wrap;
        error.Foreground = Ui.Brush(RootGrid, "SystemFillColorCriticalBrush");
        error.Visibility = Visibility.Collapsed;
        var create = SolidAccentButton("Create");
        AutomationProperties.SetAutomationId(create, "FirstLaunchCreate");
        var openExisting = new HyperlinkButton { Content = "Open Existing File…" }; // accent text, no border (the Mac's)
        AutomationProperties.SetAutomationId(openExisting, "FirstLaunchOpen");

        var passwordRow = FirstLaunchField("Password", password);
        var confirmRow = FirstLaunchField("Confirm", confirm);
        void Sync()
        {
            var usePassword = withPassword.IsChecked == true;
            passwordRow.Visibility = confirmRow.Visibility = usePassword ? Visibility.Visible : Visibility.Collapsed;
            note.Text = usePassword ? "Asked each time Gantry opens. A lost password cannot be recovered." : "Opens with your Windows login, no prompt.";
            create.IsEnabled = name.Text.Trim().Length > 0 && (!usePassword || (password.Password.Length >= 8 && password.Password == confirm.Password));
        }
        void Fail(string text)
        {
            error.Text = text;
            error.Visibility = Visibility.Visible;
        }
        void Create()
        {
            if (!create.IsEnabled) return;
            var target = LibraryFile.Target(name.Text, folder);
            if (File.Exists(target)) { Fail($"{Path.GetFileName(target)} already exists there. Open it, or pick another name."); return; }
            try { app.CreateFirstLibrary(target, name.Text.Trim(), withPassword.IsChecked == true ? password.Password : null); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail("Could not use that folder: " + ex.Message); }
            finally { password.Password = ""; confirm.Password = ""; }
        }
        name.TextChanged += (_, _) => Sync();
        password.PasswordChanged += (_, _) => Sync();
        confirm.PasswordChanged += (_, _) => Sync();
        osLogin.Checked += (_, _) => Sync();
        withPassword.Checked += (_, _) => Sync();
        KeyEventHandler enter = (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Create(); } };
        name.KeyDown += enter;
        confirm.KeyDown += enter;
        create.Click += (_, _) => Create();
        choose.Click += async (_, _) =>
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FolderPicker();
                picker.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                if (await picker.PickSingleFolderAsync() is { } picked)
                {
                    folder = picked.Path;
                    folderText.Text = FriendlyPath(folder);
                    ToolTipService.SetToolTip(folderText, folder);
                }
            }
            catch (Exception ex) { Fail("Could not choose that folder: " + ex.Message); }
        };
        async void OpenExisting()
        {
            try
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker();
                picker.FileTypeFilter.Add("." + LibraryFile.Extension);
                picker.FileTypeFilter.Add(".bastion"); // files made before the rename
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
                if (await picker.PickSingleFileAsync() is { } file) app.OpenExistingLibrary(file.Path);
            }
            catch (Exception ex) { Fail("Could not open that file: " + ex.Message); }
        }
        openExisting.Click += (_, _) => OpenExisting();

        var locationRow = new Grid { ColumnSpacing = Ui.Double("Space8") };
        locationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        locationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(choose, 1);
        locationRow.Children.Add(folderText);
        locationRow.Children.Add(choose);
        var protect = new StackPanel { Spacing = 0 };
        protect.Children.Add(osLogin);
        protect.Children.Add(withPassword);
        note.Margin = new Thickness(FirstLaunchLabelWidth + Ui.Double("Space8"), 0, 0, 0);
        error.Margin = note.Margin;

        var fields = new StackPanel { Spacing = Ui.Double("Space8") };
        fields.Children.Add(FirstLaunchField("Name", name));
        fields.Children.Add(FirstLaunchField("Location", locationRow));
        fields.Children.Add(FirstLaunchField("Protect", protect, top: true));
        fields.Children.Add(passwordRow);
        fields.Children.Add(confirmRow);
        fields.Children.Add(note);
        fields.Children.Add(error);
        var form = new StackPanel { Spacing = Ui.Double("Space16") };
        form.Children.Add(StartTitle("Welcome to Gantry", "Your connections are kept in one encrypted file."));
        form.Children.Add(fields);

        var actions = new Grid { Margin = new Thickness(0, Ui.Double("Space24"), 0, 0) };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(create, 2);
        actions.Children.Add(openExisting);
        actions.Children.Add(create);

        Sync();
        name.Loaded += (_, _) => { HideClearButton(name); name.Focus(FocusState.Programmatic); name.SelectAll(); };
        var left = FirstLaunchLeft(() => { name.Focus(FocusState.Programmatic); name.SelectAll(); }, OpenExisting);
        return FirstLaunchShell(left, form, actions, "FirstLaunch");
    }

    /// <summary>Personal has a master password: one field, Unlock, Quit.</summary>
    private FrameworkElement PersonalUnlockPanel(App app, string problem)
    {
        UseSavedTheme();
        var password = new PasswordBox { PlaceholderText = "Password" };
        AutomationProperties.SetName(password, "Library password");
        var error = Ui.Text(problem, "BodyTextStyle");
        error.Foreground = Ui.Brush(RootGrid, "SystemFillColorCriticalBrush");
        error.Visibility = problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var unlock = SolidAccentButton("Unlock");
        AutomationProperties.SetAutomationId(unlock, "PersonalUnlock");
        var quit = new Button { Content = "Quit" };
        void Unlock() { if (password.Password.Length > 0) app.UnlockPersonal(password.Password); }
        unlock.Click += (_, _) => Unlock();
        password.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Unlock(); } };
        quit.Click += (_, _) => app.Exit();
        password.Loaded += (_, _) => password.Focus(FocusState.Programmatic);
        var form = new StackPanel { Spacing = Ui.Double("Space16") };
        var file = Path.GetFileNameWithoutExtension(PersonalDocument.ChosenPath);
        form.Children.Add(StartTitle($"Unlock {file}", "Enter the library password."));
        form.Children.Add(password);
        form.Children.Add(error);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Ui.Double("Space8"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, Ui.Double("Space24"), 0, 0) };
        actions.Children.Add(quit);
        if (App.PersonalHello is { } hello)
        {
            // V13-HELLO-KEY: the signature itself opens Personal; a prompt alone opens nothing.
            var helloButton = new Button { Content = "Windows Hello" };
            AutomationProperties.SetAutomationId(helloButton, "PersonalUnlockHello");
            ToolTipService.SetToolTip(helloButton, "Unlock with face, fingerprint or PIN");
            helloButton.Click += async (_, _) =>
            {
                var (outcome, sig) = await SignHelloAsync(Convert.FromBase64String(hello.Challenge), create: false);
                if (outcome == HelloKey.Outcome.Signed && sig is not null) { app.UnlockPersonalWithHello(sig); return; }
                HelloKey.Wipe(sig);
                if (outcome == HelloKey.Outcome.Canceled) return;
                if (outcome == HelloKey.Outcome.NotFound) StaleHello.Add(PersonalHelloId);
                error.Text = outcome == HelloKey.Outcome.NotFound ? HelloResetMessage : "Windows Hello did not confirm you. Type the password instead.";
                error.Visibility = Visibility.Visible;
            };
            actions.Children.Add(helloButton);
        }
        actions.Children.Add(unlock);
        return FirstLaunchShell(FirstLaunchLeft(null, null), form, actions, "PersonalUnlockPanel");
    }

    /// <summary>The default button as the Mac draws it: solid system accent with white text in both themes (WinUI's dark
    /// accent is a pale tint). Hover and pressed use the accent's darker shades.</summary>
    private static Button SolidAccentButton(string text)
    {
        return SolidAccent(new Button { Content = text, MinWidth = 80 });
    }

    /// <summary>Make <paramref name="b"/> the solid-accent default button (start window and first launch).</summary>
    private static Button SolidAccent(Button b)
    {
        b.Style = Ui.Style("AccentButtonStyle");
        var white = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White);
        // Design audit U55: the app's accent (Settings > Appearance), not the Windows one: Accent.xaml's light-theme
        // brushes, which are solid and carry white text (AccentContrast) and follow an accent change in place.
        Microsoft.UI.Xaml.Media.Brush Accent(string key) => LightAccentBrush(key)
            ?? new Microsoft.UI.Xaml.Media.SolidColorBrush((Windows.UI.Color)Application.Current.Resources["SystemAccentColor"]);
        b.Resources["AccentButtonBackground"] = Accent("AccentFillColorDefaultBrush");
        b.Resources["AccentButtonBackgroundPointerOver"] = Accent("AccentFillColorSecondaryBrush");
        b.Resources["AccentButtonBackgroundPressed"] = Accent("AccentFillColorTertiaryBrush");
        b.Resources["AccentButtonForeground"] = white;
        b.Resources["AccentButtonForegroundPointerOver"] = white;
        b.Resources["AccentButtonForegroundPressed"] = white;
        return b;
    }

    /// <summary>No clear (×) button in the field, as on the Mac. The template's DeleteButton is shown by a visual state,
    /// so it is given no width instead of hidden.</summary>
    private static void HideClearButton(TextBox box)
    {
        if (FindChild(box, "DeleteButton") is FrameworkElement delete) { delete.MaxWidth = 0; delete.IsHitTestVisible = false; }
    }

    private static DependencyObject? FindChild(DependencyObject parent, string name)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is FrameworkElement { Name: var n } && n == name) return child;
            if (FindChild(child, name) is { } found) return found;
        }
        return null;
    }

    /// <summary>A setting before any library is open (SettingValue needs one): settings.json in the data folder.</summary>
    private static string EarlySetting(string id)
    {
        try
        {
            using var settings = SettingsClient.Open(Path.Combine(Path.GetDirectoryName(LibraryLocation.Resolve())!, "settings.json"));
            return settings.Get(id);
        }
        catch (Exception e) when (e is BastionException or IOException)
        {
            AppLog.Error($"First launch: setting {id} unreadable: {e.Message}");
            return "";
        }
    }

    /// <summary>Light or dark from appearance.mode before any brush is read (the brushes follow RootGrid's theme).</summary>
    private void UseSavedTheme() =>
        RootGrid.RequestedTheme = EarlySetting("appearance.mode") switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };

    /// <summary>One form row: the label right-aligned in a 72 px column, then the control (the Mac's layout).</summary>
    private static Grid FirstLaunchField(string label, FrameworkElement control, bool top = false)
    {
        var row = new Grid { ColumnSpacing = Ui.Double("Space8") };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(FirstLaunchLabelWidth) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var text = Ui.Text(label, "BodySecondaryTextStyle");
        text.HorizontalAlignment = HorizontalAlignment.Right;
        text.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Center;
        if (top) text.Margin = new Thickness(0, 6, 0, 0);
        AutomationProperties.SetAccessibilityView(text, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        Grid.SetColumn(control, 1);
        row.Children.Add(text);
        row.Children.Add(control);
        return row;
    }

    /// <summary>The start window's left half: product, "No documents yet.", and the quiet actions.</summary>
    private FrameworkElement FirstLaunchLeft(Action? newDocument, Action? openDocument)
    {
        var left = new Grid { Padding = new Thickness(Ui.Double("Space8"), Ui.Double("Space24"), Ui.Double("Space8"), Ui.Double("Space8")) };
        for (var i = 0; i < 4; i++) left.RowDefinitions.Add(new RowDefinition { Height = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        AddRow(left, StartHeader(), 0);
        var label = Ui.Text("Recent documents", "CaptionSecondaryTextStyle");
        label.Margin = new Thickness(Ui.Double("Space8"), Ui.Double("Space16"), 0, Ui.Double("Space4"));
        var none = Ui.Text("No documents yet.", "CaptionTertiaryTextStyle");
        none.Margin = new Thickness(Ui.Double("Space8"), 0, 0, 0);
        var top = Stack(label, none);
        top.Spacing = 0;
        AddRow(left, top, 1);
        if (newDocument is not null && openDocument is not null)
        {
            var panel = new StackPanel { Spacing = 2, Padding = new Thickness(0, Ui.Double("Space8"), 0, 0), BorderBrush = Ui.Brush(RootGrid, "DividerStrokeColorDefaultBrush"), BorderThickness = new Thickness(0, 1, 0, 0) };
            panel.Children.Add(QuietAction("New document", "\uE710", "Ctrl+Shift+N", "Create new document", newDocument));
            panel.Children.Add(QuietAction("Open document…", "\uE8E5", "Ctrl+O", "Open document", openDocument));
            AddRow(left, panel, 3);
        }
        return left;
    }

    /// <summary>Left half, hairline, and the right half's centred group (form scrolls, actions pinned, footer).</summary>
    private FrameworkElement FirstLaunchShell(FrameworkElement left, FrameworkElement form, FrameworkElement actions, string id)
    {
        var root = new Grid { Background = Ui.Brush(RootGrid, "ShellBackgroundBrush") };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(StartLeftWidth) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AutomationProperties.SetAutomationId(root, id);
        var right = new Grid
        {
            BorderBrush = Ui.Brush(RootGrid, "DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1, 0, 0, 0),
            Padding = new Thickness(Ui.Double("Space32"), Ui.Double("Space24"), Ui.Double("Space32"), Ui.Double("Space24")),
        };
        var group = new Grid { VerticalAlignment = VerticalAlignment.Center, MaxWidth = FirstLaunchContentWidth, HorizontalAlignment = HorizontalAlignment.Stretch };
        for (var i = 0; i < 3; i++) group.RowDefinitions.Add(new RowDefinition { Height = i == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        AddRow(group, new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 0);
        AddRow(group, actions, 1);
        var footer = Ui.Text("Works offline · No telemetry", "CaptionTertiaryTextStyle");
        footer.Margin = new Thickness(0, Ui.Double("Space24"), 0, 0);
        AddRow(group, footer, 2);
        right.Children.Add(group);
        Grid.SetColumn(right, 1);
        root.Children.Add(left);
        root.Children.Add(right);
        // Too narrow for both halves (a small window, or 150% zoom at 800 px): the form keeps the room, the left half goes.
        root.SizeChanged += (_, e) =>
        {
            var both = e.NewSize.Width >= StartLeftWidth + FirstLaunchRightMin;
            left.Visibility = both ? Visibility.Visible : Visibility.Collapsed;
            root.ColumnDefinitions[0].Width = new GridLength(both ? StartLeftWidth : 0);
            right.BorderThickness = new Thickness(both ? 1 : 0, 0, 0, 0);
        };
        // No system title bar (as on the Mac and the main window): the content runs to the top, this strip drags the
        // window and the caption buttons sit over the right half in the shell's colours.
        var drag = new Border { Height = Ui.Double("Space32") + Ui.Double("Space8"), VerticalAlignment = VerticalAlignment.Top, Background = _transparent };
        Grid.SetColumnSpan(drag, 2);
        root.Children.Add(drag);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(drag);
        AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Tall;
        // The saved appearance and zoom, as the main window applies them to RootGrid (this screen replaces it).
        root.RequestedTheme = RootGrid.RequestedTheme;
        var zoom = int.TryParse(EarlySetting("appearance.zoom"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var pct) && pct > 0
            ? pct / (double)ActualSizePercent : 1;
        void Scale() => ScaleToZoom(root, Bounds, zoom);
        SizeChanged += (_, _) => Scale();
        root.Loaded += (_, _) => Scale();
        ApplyFirstLaunchCaptions(root);
        root.ActualThemeChanged += (_, _) => ApplyFirstLaunchCaptions(root);
        return root;
    }

    private void ApplyFirstLaunchCaptions(FrameworkElement scope)
    {
        try
        {
            if (Ui.HighContrast || !Microsoft.UI.Windowing.AppWindowTitleBar.IsCustomizationSupported()) return;
            var key = scope.ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
            var bar = AppWindow.TitleBar;
            bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            bar.ButtonForegroundColor = bar.ButtonHoverForegroundColor = bar.ButtonPressedForegroundColor = Ui.ThemeColor(key, "TitleBarForegroundColor");
            bar.ButtonInactiveForegroundColor = Ui.ThemeColor(key, "TitleBarInactiveForegroundColor");
            bar.ButtonHoverBackgroundColor = Ui.ThemeColor(key, "TitleBarButtonHoverColor");
            bar.ButtonPressedBackgroundColor = Ui.ThemeColor(key, "TitleBarButtonPressedColor");
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or ArgumentException)
        {
            AppLog.Error($"First launch caption colours: {e.Message}");
        }
    }

    /// <summary>~\Documents\Gantry rather than C:\Users\me\Documents\Gantry.</summary>
    private static string FriendlyPath(string path)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 0 && path.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? "~" + path[home.Length..] : path;
    }
}

// The library heading's file commands (1.1): Show in Explorer, Change Password, Back Up.
public sealed partial class MainWindow
{
    private void ShowPersonalInExplorer()
    {
        var path = PersonalDocument.ChosenPath;
        if (!File.Exists(path)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { AppLog.Error($"Show in Explorer: {ex.Message}"); }
    }

    private void BackUpPersonal()
    {
        try
        {
            LibraryFile.BackUp(PersonalDocument.ChosenPath);
            Announce("Library backed up");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Error($"Back up: {ex}");
            Announce("Could not back up the library: " + ex.Message);
        }
    }

    /// <summary>Set, change or remove the master password (empty fields remove it).</summary>
    private async Task ChangePersonalPasswordAsync()
    {
        if (App.Personal is not { } personal) return;
        var has = personal.Info().HasMasterPassword;
        var password = new PasswordBox { Header = "New password", PlaceholderText = has ? "Leave empty to remove" : "8+ characters" };
        AutomationProperties.SetName(password, "New library password");
        var confirm = new PasswordBox { Header = "Confirm password" };
        AutomationProperties.SetName(confirm, "Confirm library password");
        var error = DocError();
        var note = Ui.Text("Without a password your Windows login opens the library. A lost password cannot be recovered.", "CaptionSecondaryTextStyle");
        note.TextWrapping = TextWrapping.Wrap;
        if (!await ShowModal(has ? "Change library password" : "Set library password", Stack(password, confirm, note, error), primary: "Save", cancel: "Cancel", focus: password, validate: () =>
            {
                if (password.Password != confirm.Password) return Fail(error, "Passwords do not match.");
                try
                {
                    if (password.Password.Length == 0) { if (has) personal.RemoveMasterPassword(); return true; }
                    if (password.Password.Length < 8) return Fail(error, "Use at least 8 characters.");
                    personal.SetMasterPassword(password.Password);
                    return true;
                }
                catch (BastionException ex) { return Fail(error, ex.Message); }
            })) return;
        BuildDocumentsMenu(); // "Unlock with Windows Hello" depends on the master password (V13-HELLO-KEY)
        Announce("Library password saved");
    }
}
