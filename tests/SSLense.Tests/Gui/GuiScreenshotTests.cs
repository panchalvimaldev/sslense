using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SSLense.Core.Certificates;
using SSLense.Core.Config;
using SSLense.Core.Deployment;
using SSLense.Core.Diagnostics;
using SSLense.Core.Iis;
using SSLense.Core.Reminders;
using SSLense.Core.Renewal;
using SSLense.Gui;
using SSLense.Gui.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace SSLense.Tests.Gui;

/// <summary>
/// Opens the window with sample certificates, goes through its main screens, and saves an image of each to
/// the test output's "screens" folder, so the screens can be reviewed without a server (docs/design/gui-redesign.md).
/// </summary>
public sealed class GuiScreenshotTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    /// <summary>A transparent page shows as black on a dark page or in an image viewer, as one forum reader saw.</summary>
    [Fact]
    public void TheDocumentationScreenshots_HaveNoTransparency()
    {
        var images = Directory.GetFiles(Path.Combine(RepositoryRoot(), "docs", "images", "app"), "*.png");
        Assert.NotEmpty(images);
        foreach (var image in images)
        {
            using var file = File.OpenRead(image);
            var header = new byte[26];
            file.ReadExactly(header);

            // Byte 25 of a PNG is its colour type: 2 is RGB with no alpha channel.
            Assert.True(header[25] == 2, $"{Path.GetFileName(image)} has colour type {header[25]}, not RGB without transparency.");
        }
    }

    [Fact]
    public void TheMainScreens_RenderWithSampleCertificates()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "screens");
        Directory.CreateDirectory(folder);
        GuiThread.Run(() =>
        {
            using var provider = BuildViewModels();
            var main = provider.GetRequiredService<MainViewModel>();
            var window = new MainWindow(main)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, ShowActivated = false,
                Width = 1280, Height = 800
            };
            // Screens are compared at 100%, whatever text size this machine uses.
            window.Zoom = 1;
            window.Show();
            Settle();

            var certificates = main.Certificates;
            Assert.Equal(5, certificates.TotalCount);
            Assert.Equal(2, certificates.AttentionCount);
            Save(window, folder, "01-certificates-summary");

            // A table, not a list beside the details: problems first, then what expires soonest.
            Assert.Equal(
                ["shop.example.com", "www.domain3.co.uk", "www.domain1.co.uk", "blog.example.com", "www.domain2.co.uk"],
                certificates.CertificatesView.Cast<CertificateRowViewModel>().Select(row => row.Title));
            var table = Find<DataGrid>(window).Single(grid => System.Windows.Automation.AutomationProperties.GetName(grid) == "Certificates");
            Assert.True(table.IsVisible);
            // Moving through the table does not open a certificate; Enter does, and the way back returns to the table.
            table.SelectedIndex = 1;
            Settle();
            Assert.True(certificates.ShowOverview);
            table.Focus();
            table.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(table)!, 0, System.Windows.Input.Key.Enter) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            WaitForDetails(certificates.Details);
            Assert.Equal("www.domain3.co.uk", certificates.SelectedCertificate?.Title);
            Assert.False(table.IsVisible);
            var back = Find<Button>(window).Single(button => button.IsVisible && System.Windows.Automation.AutomationProperties.GetName(button) == "Back to all certificates");
            back.Command.Execute(null);
            Settle();
            Assert.True(certificates.ShowOverview);
            Assert.True(table.IsVisible);

            certificates.SelectedCertificate = certificates.Certificates.Single(row => row.Title == "www.domain3.co.uk");
            WaitForDetails(certificates.Details);
            Assert.Equal("Main/www.domain3.co.uk", certificates.Details.SelectedSite);
            Save(window, folder, "02-certificate-bought-due");

            certificates.SelectedCertificate = certificates.Certificates.Single(row => row.Title == "shop.example.com");
            WaitForDetails(certificates.Details);
            Save(window, folder, "03-certificate-renewal-failed");

            SelectSection(window, "Certificate");
            Save(window, folder, "04-certificate-section");
            SelectSection(window, "After install");
            Save(window, folder, "05-after-install-section");
            SelectSection(window, "Reminders");
            Save(window, folder, "05b-reminders-section");
            ClickReminder(window, 3);
            WaitFor(() => !certificates.Details.IsBusy && ReminderList(window).SelectedIndex == 3 && certificates.Details.ReminderState.Contains("Off until", StringComparison.Ordinal));
            Assert.Equal(3, ReminderList(window).SelectedIndex);
            Assert.Contains("Off until", certificates.Details.ReminderState, StringComparison.Ordinal);
            ClickReminder(window, 1);
            WaitFor(() => !certificates.Details.IsBusy && ReminderList(window).SelectedIndex == 1 && certificates.Details.ReminderState.Contains("Snoozed until", StringComparison.Ordinal));
            Assert.Equal(1, ReminderList(window).SelectedIndex);
            Assert.Contains("Snoozed until", certificates.Details.ReminderState, StringComparison.Ordinal);
            Assert.Null(certificates.Details.ErrorMessage);
            Save(window, folder, "05d-reminders-snoozed");
            SelectSection(window, "Status");

            // Check, and the ⋯ menu, which must open with its actions.
            // Pressed as a person would: through the button, not its command.
            var check = Find<Button>(window).Single(button => button.IsVisible && System.Windows.Automation.AutomationProperties.GetName(button) == "Check");
            Assert.True(check.IsEnabled);
            ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(check)
                .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();
            WaitFor(() => certificates.Details.LastCheckPassed is not null);
            Assert.True(certificates.Details.LastCheckPassed);
            Save(window, folder, "05c-checked");
            var more = Find<Button>(window).Single(button => button.IsVisible && System.Windows.Automation.AutomationProperties.GetName(button) == "More actions");
            more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            WaitFor(() => more.ContextMenu?.IsOpen == true);
            Assert.True(more.ContextMenu!.IsOpen);
            Assert.Equal(9, more.ContextMenu.Items.OfType<MenuItem>().Count());
            Assert.Contains(more.ContextMenu.Items.OfType<MenuItem>(), item => (string)item.Header == "Stop managing, keep it in IIS…" && item.IsVisible);
            Assert.Contains(more.ContextMenu.Items.OfType<MenuItem>(), item => (string)item.Header == "Revoke and replace (key compromised)…" && item.IsVisible);
            more.ContextMenu.IsOpen = false;
            Settle();

            // History, with the previous certificate to roll back to.
            SelectSection(window, "History");
            WaitFor(() => certificates.Details.CanRollBack);
            Assert.True(certificates.Details.CanRollBack);
            Save(window, folder, "05e-history");
            SelectSection(window, "Status");

            // A certificate shared by two IIS sites.
            certificates.SelectedCertificate = certificates.Certificates.Single(row => row.Title == "blog.example.com");
            WaitForDetails(certificates.Details);
            Assert.True(certificates.Details.ShowSites);
            SelectSection(window, "Sites");
            Assert.Equal(2, certificates.Details.SharedSites.Count);
            Save(window, folder, "05f-sites");
            SelectSection(window, "Status");

            main.SelectedTab = main.Tabs[1];
            Settle();
            var healthChecks = provider.GetRequiredService<HealthViewModel>();
            healthChecks.RunCommand.Execute(null);
            WaitFor(() => healthChecks.Results.Count == 3);
            Save(window, folder, "06-activity");

            // Unused certificates: found, listed with why each can go, nothing removed.
            var unused = Find<Expander>(window).Single(expander => expander.IsVisible && Equals(expander.Header, "Unused certificates"));
            unused.IsExpanded = true;
            Settle();
            healthChecks.FindUnusedCommand.Execute(null);
            WaitFor(() => healthChecks.UnusedCertificates.Count == 3);
            Assert.Equal(3, healthChecks.UnusedCertificates.Count);
            unused.BringIntoView();
            Settle();
            Save(window, folder, "06b-activity-unused");

            main.SelectedTab = main.Tabs[2];
            Settle();
            Save(window, folder, "07-settings");
            provider.GetRequiredService<SettingsViewModel>().ShowSection("Notifications");
            Settle();
            Save(window, folder, "07b-settings-notifications");
            provider.GetRequiredService<SettingsViewModel>().ShowSection("Reminders");
            Settle();
            Assert.Null(provider.GetRequiredService<SettingsViewModel>().ErrorMessage);
            Save(window, folder, "07e-settings-reminders");
            provider.GetRequiredService<SettingsViewModel>().ShowSection("Certificate authorities");
            Settle();
            Save(window, folder, "07c-settings-authorities");
            provider.GetRequiredService<SettingsViewModel>().ShowSection("DNS providers");
            Settle();
            Save(window, folder, "07d-settings-dns");

            main.AddCertificateCommand.Execute(null);
            Settle();
            Assert.True(main.IsAddingCertificate);
            Save(window, folder, "08-add-certificate");

            var add = provider.GetRequiredService<AddCertificateViewModel>();
            string[] sources = [AddCertificateViewModel.Automatic, AddCertificateViewModel.File, AddCertificateViewModel.Request, AddCertificateViewModel.Watch];
            for (var index = 0; index < sources.Length; index++)
            {
                add.Sources[index].Choose.Execute(null);
                Settle();
                Assert.Equal(sources[index], add.Source);
                Save(window, folder, $"{9 + index:00}-add-{sources[index]}");
                if (sources[index] == AddCertificateViewModel.Automatic)
                {
                    // The host names, on a site with three certificates: which certificate has each, and what the choice does.
                    Assert.Contains("Main/www.domain5.co.uk", provider.GetRequiredService<IssueCertificateViewModel>().Outcome, StringComparison.Ordinal);
                    Find<ScrollViewer>(window).First(viewer => viewer.IsVisible && viewer.ScrollableHeight > 0).ScrollToEnd();
                    Settle();
                    Save(window, folder, "09b-add-automatic-hosts");

                    // Step 2: the account, the CA and the checks, which must pass before Issue certificate is enabled.
                    var issue = provider.GetRequiredService<IssueCertificateViewModel>();
                    Assert.True(issue.NextCommand.CanExecute(null));
                    issue.NextCommand.Execute(null);
                    Settle();
                    Assert.True(issue.IsStepTwo);
                    issue.PreflightCommand.Execute(null);
                    WaitFor(() => issue.PreflightPassed);
                    Assert.True(issue.IssueCommand.CanExecute(null));
                    Save(window, folder, "09c-add-automatic-checks");
                    issue.BackCommand.Execute(null);
                    Settle();

                    // DNS validation through a provider, with a wildcard among the certificate's names.
                    issue.UseDnsProvider = true;
                    issue.CertificateNames = "domain5.co.uk, *.domain5.co.uk";
                    Settle();
                    Assert.True(issue.UsesDns);
                    Find<ScrollViewer>(window).First(viewer => viewer.IsVisible && viewer.ScrollableHeight > 0).ScrollToEnd();
                    Settle();
                    Save(window, folder, "09d-add-automatic-dns");

                    // Manual DNS: the records to create, shown while issuing waits for them.
                    issue.UseDnsManual = true;
                    Settle();
                    Assert.True(issue.NextCommand.CanExecute(null));
                    issue.NextCommand.Execute(null);
                    Settle();
                    issue.PreflightCommand.Execute(null);
                    WaitFor(() => issue.PreflightPassed);
                    Assert.True(issue.IssueCommand.CanExecute(null));
                    issue.IssueCommand.Execute(null);
                    WaitFor(() => issue.ManualRecords.Count == 2);
                    Assert.Equal(2, issue.ManualRecords.Count);
                    Find<ScrollViewer>(window).First(viewer => viewer.IsVisible && viewer.ScrollableHeight > 0).ScrollToTop();
                    Settle();
                    Save(window, folder, "09e-add-manual-dns");
                    issue.CancelCommand.Execute(null);
                    WaitFor(() => !issue.IsBusy);
                    issue.StartOverCommand.Execute(null);
                    Settle();
                }

            }

            Assert.Equal(2, add.OtherProviders.Bindings.Count(row => row.CanAdopt));
            add.OtherProviders.Bindings.First(row => row.CanAdopt).IsChecked = true;
            Assert.Equal("Watch 1 certificate", add.OtherProviders.AdoptCheckedLabel);

            // Install renewal, from a bought certificate that is due.
            main.SelectedTab = main.Tabs[0];
            Settle();
            certificates.SelectedCertificate = certificates.Certificates.Single(row => row.Title == "www.domain3.co.uk");
            Settle();
            certificates.Details.InstallRenewalCommand.Execute(null);
            Settle();
            var dialog = certificates.Details.InstallRenewal;
            Assert.True(dialog.IsOpen);
            Assert.True(dialog.UsePfx);
            Save(window, folder, "13-install-renewal");
            dialog.PfxPath = @"C:\Users\admin\Downloads\domain3-renewed.pfx";
            dialog.NextCommand.Execute(null);
            Settle();
            Save(window, folder, "14-install-renewal-confirm");
            dialog.CloseCommand.Execute(null);

            window.Close();
        });
        output.WriteLine($"Screens saved to {folder}");
    }

    /// <summary>Waits until the selected certificate and its reminders have loaded, so an image shows them.</summary>
    private static void WaitForDetails(CertificateDetailsViewModel details) =>
        WaitFor(() => !details.IsBusy && !string.IsNullOrEmpty(details.ReminderState));

    private static ListBox ReminderList(Window window) =>
        Find<ListBox>(window).Single(list => list.IsVisible && System.Windows.Automation.AutomationProperties.GetName(list) == "Reminders for this certificate");

    /// <summary>Clicks a reminder choice with the mouse button, as a person would.</summary>
    private static void ClickReminder(Window window, int index)
    {
        var item = (ListBoxItem)ReminderList(window).ItemContainerGenerator.ContainerFromIndex(index);
        item.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent
        });
        Settle();
    }

    private static void SelectSection(Window window, string header)
    {
        var tabs = Find<TabControl>(window).First(control => control.IsVisible && control.Items.OfType<TabItem>().Any(item => Equals(item.Header, "Status")));
        tabs.SelectedItem = tabs.Items.OfType<TabItem>().Single(item => Equals(item.Header, header));
        Settle();
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var descendant in Find<T>(child)) yield return descendant;
        }
    }

    /// <summary>Runs the UI thread until the condition holds, for work that finishes on another thread first.</summary>
    private static void WaitFor(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < until)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(20);
        }

        Settle();
    }

    /// <summary>Lets bindings, layout and the view models' completed tasks run.</summary>
    private static void Settle()
    {
        for (var round = 0; round < 6; round++)
        {
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>
    /// Every control a person can use is reachable with Tab and has a name a screen reader can say
    /// (docs/design/accessibility.md). Checked on every screen the test saves.
    /// </summary>
    private static void AssertAccessible(Window window, string screen)
    {
        var problems = new List<string>();
        foreach (var control in Find<Control>(window).Where(control => control.IsVisible && control is ButtonBase or TextBox or PasswordBox or ComboBox or ListBox or DataGrid && !IsTemplatePart(control)))
        {
            var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(control);
            var label = $"{control.GetType().Name} '{control.Name}' in {DescribeParent(control)} (bound to {(control is TextBox box ? box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path : null) ?? control.ToolTip})";
            if (string.IsNullOrWhiteSpace(peer?.GetName()))
            {
                problems.Add($"{label}: no accessible name");
            }

            // A list is reached through its items, which take the focus; it only must not be skipped altogether.
            var reachable = control is ListBox or DataGrid
                ? KeyboardNavigation.GetTabNavigation(control) != KeyboardNavigationMode.None
                : control.Focusable && KeyboardNavigation.GetIsTabStop(control);
            if (!reachable)
            {
                problems.Add($"{label}: not reachable with Tab");
            }
        }

        Assert.True(problems.Count == 0, $"{screen}:{Environment.NewLine}{string.Join(Environment.NewLine, problems.Distinct())}");
    }

    /// <summary>A part of another control's template, such as a scroll bar's arrows or a combo box's drop-down button: the owner has the name and the focus.</summary>
    private static bool IsTemplatePart(Control control) =>
        control.TemplatedParent is Control owner && owner != control && owner is ScrollBar or ComboBox or ScrollViewer or Expander or DataGrid or Slider || control is RepeatButton or DataGridColumnHeader or DataGridRowHeader;

    private static string DescribeParent(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is UserControl or Window)
            {
                return parent.GetType().Name;
            }
        }

        return "?";
    }

    private static void Save(Window window, string folder, string name)
    {
        AssertAccessible(window, name);
        var content = (FrameworkElement)window.Content;
        content.UpdateLayout();
        var (width, height) = ((int)content.ActualWidth, (int)content.ActualHeight);

        // The page colour belongs to the window, not its content, so it is drawn first, and the picture is saved without an
        // alpha channel: a transparent page would show as black on a dark page or in an image viewer.
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen())
        {
            drawing.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(background);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0)));
        using (var file = File.Create(Path.Combine(folder, name + ".png")))
        {
            encoder.Save(file);
        }

        // The documentation site's screenshots (docs-site/), written on request, as docs/cli.md and docs/errors.md are.
        if (Environment.GetEnvironmentVariable("SSLENSE_UPDATE_SCREENSHOTS") == "1" && DocumentationImages.TryGetValue(name, out var documented))
        {
            var images = Path.Combine(RepositoryRoot(), "docs", "images", "app");
            Directory.CreateDirectory(images);
            File.Copy(Path.Combine(folder, name + ".png"), Path.Combine(images, documented + ".png"), overwrite: true);
        }
    }

    /// <summary>The screens the documentation shows, by the name each has in docs/images/app.</summary>
    private static readonly IReadOnlyDictionary<string, string> DocumentationImages = new Dictionary<string, string>
    {
        ["01-certificates-summary"] = "certificates",
        ["02-certificate-bought-due"] = "certificate-bought",
        ["03-certificate-renewal-failed"] = "certificate-renewal-failed",
        ["04-certificate-section"] = "certificate-details",
        ["05-after-install-section"] = "after-install",
        ["05b-reminders-section"] = "certificate-reminders",
        ["05c-checked"] = "certificate-checked",
        ["05e-history"] = "certificate-history",
        ["05f-sites"] = "certificate-sites",
        ["06-activity"] = "activity",
        ["06b-activity-unused"] = "activity-unused-certificates",
        ["09d-add-automatic-dns"] = "issue-dns-provider",
        ["09e-add-manual-dns"] = "issue-manual-dns-records",
        ["07-settings"] = "settings-general",
        ["07b-settings-notifications"] = "settings-notifications",
        ["07e-settings-reminders"] = "settings-reminders",
        ["07c-settings-authorities"] = "settings-certificate-authorities",
        ["07d-settings-dns"] = "settings-dns-providers",
        ["08-add-certificate"] = "add-certificate",
        ["09-add-automatic"] = "issue-step-1",
        ["09b-add-automatic-hosts"] = "issue-host-names",
        ["09c-add-automatic-checks"] = "issue-step-2",
        ["10-add-file"] = "add-from-file",
        ["11-add-request"] = "add-request",
        ["12-add-watch"] = "add-watch",
        ["13-install-renewal"] = "install-renewal",
        ["14-install-renewal-confirm"] = "install-renewal-confirm"
    };

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "SSLense.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("The repository root was not found.");
    }

    /// <summary>The view models as the app registers them, with sample certificates behind them.</summary>
    private static ServiceProvider BuildViewModels()
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<IssueCertificateViewModel>();
        services.AddSingleton<OtherProvidersViewModel>();
        services.AddSingleton<CertificateDetailsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<HealthViewModel>();
        services.AddSingleton<LogsViewModel>();
        services.AddSingleton<AddCertificateViewModel>();
        services.AddSingleton<ActivityViewModel>();
        services.AddSingleton<InstallRenewalViewModel>();
        services.AddSingleton<MainViewModel>();

        var records = SampleRecords();
        var renewal = new Mock<IRenewalService> { DefaultValue = DefaultValue.Mock };
        renewal.Setup(value => value.GetStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(records.Select(Status).ToArray());
        var management = new Mock<ICertificateManagementService> { DefaultValue = DefaultValue.Mock };
        management.Setup(value => value.GetDetailsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, CancellationToken _) => Details(records.Single(record => record.SiteName == name)));
        management.Setup(value => value.CheckServedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(async (string name, CancellationToken _) => { await Task.Delay(40); return new CertificateCheckResult(true, $"https://{records.Single(record => record.SiteName == name).Hosts[0]} serves the expected certificate."); });
        var reminders = new Mock<IReminderService> { DefaultValue = DefaultValue.Mock };
        // Saves like the real store: the next overview shows the new setting.
        reminders.Setup(value => value.GetOverviewAsync(It.IsAny<CancellationToken>()))
            .Returns(async () => { await Task.Delay(40); return new ReminderOverview(new ReminderConfig(), records.ToArray(), null); });
        reminders.Setup(value => value.GetOutlookAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new ReminderOutlook(Now.AddMinutes(-20), Now.Date.AddDays(1).AddHours(9), Now.Date.AddDays(1).AddHours(9), []));
        reminders.Setup(value => value.SetCertificateRemindersAsync(It.IsAny<string>(), It.IsAny<ReminderMode>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Callback<string, ReminderMode, int?, CancellationToken>((name, mode, days, _) =>
            {
                var index = Array.FindIndex(records, record => record.SiteName == name);
                records[index] = records[index] with { Reminders = mode, SnoozedUntil = days is { } d ? DateTimeOffset.UtcNow.AddDays(d) : null };
            })
            .Returns(() => Task.Delay(40));
        var deployment = new Mock<IDeploymentService> { DefaultValue = DefaultValue.Mock };
        deployment.Setup(value => value.ListAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string site, CancellationToken _) => new DeploymentOverview(site, "AB12", [], null, false));
        var imported = new Mock<IImportedCertificateService> { DefaultValue = DefaultValue.Mock };
        imported.Setup(value => value.DiscoverAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new DiscoveredBinding("Main", "www.domain1.co.uk", 443, "AA01", "Sectigo RSA Domain Validation Secure Server CA", Now.AddDays(40), true, "Main"),
            new DiscoveredBinding("Main", "www.domain2.co.uk", 443, "AA02", "Sectigo RSA Domain Validation Secure Server CA", Now.AddDays(60), true, "Main/www.domain2.co.uk"),
            new DiscoveredBinding("Main", "www.domain3.co.uk", 443, "AA03", "Sectigo RSA Domain Validation Secure Server CA", Now.AddDays(9), true, "Main/www.domain3.co.uk"),
            new DiscoveredBinding("Intranet", "intranet.example.local", 443, "AA04", "Example Internal CA", Now.AddDays(110), false),
            new DiscoveredBinding("Legacy", "legacy.example.com", 443, "AA05", "DigiCert Global G2 TLS RSA SHA256 2020 CA1", Now.AddDays(17), false),
            new DiscoveredBinding("Legacy", "old.example.com", 443, null, null, null, false)
        ]);
        services.AddSingleton(imported.Object);
        var pending = new Mock<IPendingRequestStore> { DefaultValue = DefaultValue.Mock };
        pending.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
            [new PendingCertificateRequest("Main/www.domain4.co.uk", ["www.domain4.co.uk"], "key", "RSA2048",
                "-----BEGIN CERTIFICATE REQUEST-----\nMIIC...sample...\n-----END CERTIFICATE REQUEST-----", Now.AddDays(-2))]);
        pending.Setup(value => value.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((PendingCertificateRequest?)null);
        services.AddSingleton(pending.Object);
        var iis = new Mock<IIisService> { DefaultValue = DefaultValue.Mock };
        iis.Setup(value => value.GetSitesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new IisSite(1, "Main", "Started", @"C:\inetpub\main",
            [
                new IisBinding("https", "*", 443, "www.domain1.co.uk", "AA01", "My", true), new IisBinding("http", "*", 80, "www.domain1.co.uk", null, null, false),
                new IisBinding("https", "*", 443, "www.domain2.co.uk", "AA02", "My", true), new IisBinding("http", "*", 80, "www.domain2.co.uk", null, null, false),
                new IisBinding("https", "*", 443, "www.domain3.co.uk", "AA03", "My", true), new IisBinding("http", "*", 80, "www.domain3.co.uk", null, null, false),
                new IisBinding("http", "*", 80, "www.domain5.co.uk", null, null, false)
            ]),
            new IisSite(2, "Blog", "Started", @"C:\inetpub\blog", [new IisBinding("http", "*", 80, "blog.example.com", null, null, false)]),
            new IisSite(3, "Docs", "Started", @"C:\inetpub\docs", [new IisBinding("https", "*", 443, "docs.example.com", "3F2A", "My", true)])
        ]);
        services.AddSingleton(iis.Object);
        var managedStore = new Mock<IManagedCertificateStore> { DefaultValue = DefaultValue.Mock };
        managedStore.Setup(value => value.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => records.ToArray());
        services.AddSingleton(managedStore.Object);
        var authorities = new Mock<SSLense.Core.Acme.ICertificateAuthorityService> { DefaultValue = DefaultValue.Mock };
        authorities.Setup(value => value.ListAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new SSLense.Core.Acme.CertificateAuthorityOverview("letsencrypt-staging", "Let's Encrypt staging", new Uri("https://acme-staging-v02.api.letsencrypt.org/directory"), true, true, false, ["letsencrypt.org"], ["Blog", "Shop"]),
            new SSLense.Core.Acme.CertificateAuthorityOverview("letsencrypt", "Let's Encrypt", new Uri("https://acme-v02.api.letsencrypt.org/directory"), false, true, false, ["letsencrypt.org"], []),
            new SSLense.Core.Acme.CertificateAuthorityOverview("zerossl", "ZeroSSL", new Uri("https://acme.zerossl.com/v2/DV90"), false, false, true, ["sectigo.com"], []),
            new SSLense.Core.Acme.CertificateAuthorityOverview("google", "Google Trust Services", new Uri("https://dv.acme-v02.api.pki.goog/directory"), false, false, true, ["pki.goog"], [])
        ]);
        services.AddSingleton(authorities.Object);
        var dns = new Mock<SSLense.Core.DnsValidation.IDnsProviderService> { DefaultValue = DefaultValue.Mock };
        dns.Setup(value => value.ListAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new SSLense.Core.DnsValidation.DnsProviderOverview("example-cloudflare", SSLense.Core.DnsValidation.DnsProviderType.Cloudflare, "example.com", "0123456789abcdef"),
            new SSLense.Core.DnsValidation.DnsProviderOverview("domain1-script", SSLense.Core.DnsValidation.DnsProviderType.Script, "domain1.co.uk", null, "9F86D081884C7D659A2FEAA0C55AD015A3BF4F1B2B0B822CD15D6C15B0F00A08"),
            new SSLense.Core.DnsValidation.DnsProviderOverview("intranet-acme-dns", SSLense.Core.DnsValidation.DnsProviderType.AcmeDns, "example.local", null, null, "_acme-challenge.example.local CNAME 8e5700ea.auth.acme-dns.io")
        ]);
        services.AddSingleton(dns.Object);
        var settings = new Mock<ISettingsService> { DefaultValue = DefaultValue.Mock };
        settings.Setup(value => value.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new AppConfig { DefaultEmail = "ops@example.com" });
        services.AddSingleton(settings.Object);
        var notifications = new Mock<SSLense.Core.Notifications.INotificationSettingsService> { DefaultValue = DefaultValue.Mock };
        notifications.Setup(value => value.GetOverviewAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
            new SSLense.Core.Notifications.NotificationOverview(
                new SSLense.Core.Notifications.EmailOverview("smtp.example.com", 587, SmtpSecurity.StartTls, SmtpAuthentication.Password,
                    "sslense@example.com", true, "sslense@example.com", ["ops@example.com"]),
                [], null, true, false));
        services.AddSingleton(notifications.Object);
        var health = new Mock<IHealthCheckService> { DefaultValue = DefaultValue.Mock };
        health.Setup(value => value.RunAsync(It.IsAny<IProgress<SSLense.Core.ProgressEvent>>(), It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new HealthCheckResult("Renewal service", HealthStatus.Pass, "Running; last check 12 minutes ago."),
            new HealthCheckResult("Port 80 for shop.example.com", HealthStatus.Fail, "Let's Encrypt could not reach the site on port 80.", "Open port 80 in the Windows firewall, or switch the certificate to DNS validation."),
            new HealthCheckResult("Notifications", HealthStatus.Warning, "No email or chat channel is set up.", "Add one in Settings, Notifications, and send a test.")
        ]);
        health.Setup(value => value.RunQuickAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var preflight = new Mock<SSLense.Core.Validation.IPreflightService> { DefaultValue = DefaultValue.Mock };
        preflight.Setup(value => value.CheckAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string site, IReadOnlyList<string> hosts, CancellationToken _) =>
                new SSLense.Core.Validation.PreflightCheck[] { new("Administrator", true, "SSLense is elevated."), new("IIS site", true, $"IIS site '{site}' was found.") }
                    .Concat(hosts.SelectMany(host => new SSLense.Core.Validation.PreflightCheck[]
                    {
                        new($"HTTP binding: {host}", true, "Port 80 binding is configured."),
                        new($"HTTP reachability: {host}", true, "Host responded with HTTP 200.")
                    }))
                    .Append(new("Challenge folder", true, "The ACME challenge folder is writable."))
                    .ToArray());
        preflight.Setup(value => value.CheckDnsAsync(It.IsAny<SSLense.Core.Validation.DnsPreflightRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SSLense.Core.Validation.PreflightCheck[]
            {
                new("Administrator", true, "SSLense is elevated."),
                new("Names", true, "domain5.co.uk and *.domain5.co.uk can be validated through DNS."),
                new("CAA", true, "No CAA record prevents Let's Encrypt from issuing.")
            });
        services.AddSingleton(preflight.Object);
        var acme = new Mock<SSLense.Core.Acme.IAcmeService> { DefaultValue = DefaultValue.Mock };
        acme.Setup(value => value.IssueAsync(It.IsAny<SSLense.Core.Acme.AcmeIssueRequest>(), It.IsAny<IProgress<SSLense.Core.ProgressEvent>>(), It.IsAny<CancellationToken>()))
            .Returns(async (SSLense.Core.Acme.AcmeIssueRequest request, IProgress<SSLense.Core.ProgressEvent>? _, CancellationToken token) =>
            {
                // Manual DNS: SSLense shows the records and waits until they are created, or the issue is cancelled.
                await request.ConfirmManualDns!(
                [
                    new SSLense.Core.DnsValidation.DnsTxtRecord("_acme-challenge.domain5.co.uk", "gfj9Xq...Rg85nM"),
                    new SSLense.Core.DnsValidation.DnsTxtRecord("_acme-challenge.domain5.co.uk", "LoqXcY...Pw2sA4")
                ], token);
                throw new OperationCanceledException(token);
            });
        services.AddSingleton(acme.Object);
        var history = new Mock<ICertificateHistoryService> { DefaultValue = DefaultValue.Mock };
        history.Setup(value => value.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, CancellationToken _) => new CertificateHistoryView(name,
            [
                new(Now.AddHours(-5), Guid.Empty, name, CertificateHistoryKind.RenewalFailed, "Let's Encrypt could not reach the site on port 80 (connection timed out)."),
                new(Now.AddDays(-60), Guid.Empty, name, CertificateHistoryKind.Renewed, "Renewed; replaced 9C1B…44E0.", "3F2A9C0D1E8B7A6C5D4E3F2A1B0C9D8E7F6A5B4C", "9C1B2D3E4F5A6B7C8D9E0F1A2B3C4D5E6F7A44E0"),
                new(Now.AddDays(-120), Guid.Empty, name, CertificateHistoryKind.Issued, "Issued by Let's Encrypt staging.")
            ], new RollbackOption(true, $"Roll back binds the previous certificate, valid until {Now.AddDays(-30):d MMM yyyy}, again.", "9C1B2D3E4F5A6B7C8D9E0F1A2B3C4D5E6F7A44E0", Now.AddDays(-30))));
        services.AddSingleton(history.Object);
        var cleanup = new Mock<ICertificateCleanupService> { DefaultValue = DefaultValue.Mock };
        cleanup.Setup(value => value.FindAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new CleanupCandidate("1A2B3C4D5E6F708192A3B4C5D6E7F8091A2B3C4D", "shop.example.com", "(STAGING) Let's Encrypt", Now.AddDays(-40), "Expired, and nothing uses it."),
            new CleanupCandidate("2B3C4D5E6F708192A3B4C5D6E7F8091A2B3C4D5E", "test.example.com", "(STAGING) Let's Encrypt", Now.AddDays(50), "From a test certificate authority, and nothing uses it."),
            new CleanupCandidate("3C4D5E6F708192A3B4C5D6E7F8091A2B3C4D5E6F", "blog.example.com", "(STAGING) Let's Encrypt", Now.AddDays(20), "Replaced by a newer certificate for the same names.")
        ]);
        services.AddSingleton(cleanup.Object);
        services.AddSingleton(renewal.Object);
        services.AddSingleton(management.Object);
        services.AddSingleton(reminders.Object);
        services.AddSingleton(deployment.Object);
        services.AddSingleton(health.Object);

        var configured = new HashSet<Type> { typeof(IManagedCertificateStore), typeof(IRenewalService), typeof(ICertificateManagementService), typeof(IReminderService), typeof(IDeploymentService), typeof(IHealthCheckService), typeof(ISettingsService), typeof(SSLense.Core.Notifications.INotificationSettingsService), typeof(IImportedCertificateService), typeof(IPendingRequestStore), typeof(IIisService), typeof(SSLense.Core.Acme.ICertificateAuthorityService), typeof(SSLense.Core.DnsValidation.IDnsProviderService), typeof(SSLense.Core.Validation.IPreflightService), typeof(SSLense.Core.Acme.IAcmeService), typeof(ICertificateHistoryService), typeof(ICertificateCleanupService) };
        var coreServices = typeof(MainViewModel).Assembly.GetTypes()
            .Where(type => type.Namespace == typeof(MainViewModel).Namespace && type.IsClass && !type.IsAbstract)
            .SelectMany(type => type.GetConstructors())
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .Where(type => type.IsInterface && !type.IsGenericType && type != typeof(INavigationService) && !configured.Contains(type))
            .Distinct();
        foreach (var type in coreServices)
        {
            var mock = (Mock)Activator.CreateInstance(typeof(Mock<>).MakeGenericType(type))!;
            mock.DefaultValue = DefaultValue.Mock;
            services.AddSingleton(type, mock.Object);
        }

        return services.BuildServiceProvider();
    }

    /// <summary>Three bought certificates on one site, as on the server that asked for it, and two from Let's Encrypt.</summary>
    private static ManagedCertificate[] SampleRecords() =>
    [
        Record("Main", "www.domain1.co.uk", 40, CertificateSource.Imported),
        Record("Main/www.domain2.co.uk", "www.domain2.co.uk", 60, CertificateSource.Imported),
        Record("Main/www.domain3.co.uk", "www.domain3.co.uk", 9, CertificateSource.Imported),
        // DNS-validated, so it can be shared: the Docs site uses it too.
        Record("Blog", "blog.example.com", 52, CertificateSource.Acme) with
        {
            CertificateNames = ["example.com", "*.example.com"],
            ValidationMethod = SSLense.Core.Config.ValidationMethod.Dns01Provider,
            AdditionalTargets = [new CertificateTarget("Docs", ["docs.example.com"])]
        },
        Record("Shop", "shop.example.com", 26, CertificateSource.Acme) with
        {
            LastRenewalAttempt = Now.AddHours(-5),
            LastRenewalSucceeded = false,
            LastRenewalMessage = "Let's Encrypt could not reach http://shop.example.com/.well-known/acme-challenge/ on port 80 (connection timed out)",
            ConsecutiveFailures = 2
        }
    ];

    private static ManagedCertificate Record(string name, string host, int days, CertificateSource source) =>
        new(name, [host], "ops@example.com", "3F2A9C0D1E8B7A6C5D4E3F2A1B0C9D8E7F6A5B4C", Now.AddDays(days - 365), Now.AddDays(days),
            Source: source, Issuer: source == CertificateSource.Imported ? "Sectigo RSA Domain Validation Secure Server CA" : "(STAGING) Let's Encrypt",
            LastRemindedAt: days < 14 ? Now.AddHours(-10) : null);

    private static ManagedCertificateStatus Status(ManagedCertificate record) =>
        new(record.SiteName, record.Hosts, record.NotBefore, record.NotAfter, (int)(record.NotAfter - Now).TotalDays + 1, record.Thumbprint,
            record.LastRenewalAttempt, record.LastRenewalSucceeded, record.LastRenewalMessage,
            Source: record.Source, Issuer: record.Issuer, ValidationMethod: record.ValidationMethod, CertificateNames: record.CertificateNames);

    private static CertificateDetails Details(ManagedCertificate record) =>
        new(record.SiteName, record.Hosts, record.Thumbprint, record.Issuer!, record.NotBefore, record.NotAfter,
            [ManagedCertificateNames.IisSiteOf(record.SiteName)],
            [$"{Now.AddDays(-10):yyyy-MM-dd HH:mm} Checked: https://{record.Hosts[0]} serves the expected certificate."],
            AuthorityName: record.Source == CertificateSource.Imported ? "Another provider" : "Let's Encrypt staging",
            Source: record.Source, AdditionalTargets: record.AdditionalTargets);
}
