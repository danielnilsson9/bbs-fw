using System.Globalization;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using BBSFW.Model;

namespace BBSFW.Portable;

public sealed class MainWindow : Window
{
    private readonly ComboBox ports = new() { MinWidth = 270 };
    private readonly ComboBox controller = new()
    {
        ItemsSource = new[] { BbsfwConnection.Controller.BBS02, BbsfwConnection.Controller.BBSHD, BbsfwConnection.Controller.TSDZ2 },
        SelectedIndex = 0, MinWidth = 100
    };
    private readonly TextBlock connectionStatus = new() { Text = "Disconnected · BBS-FW required" };
    private readonly TextBlock status = new() { Text = "Read from the controller or open an existing XML configuration.", TextWrapping = TextWrapping.Wrap };
    private readonly TabControl tabs = new();
    private readonly TextBox log = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap };
    private readonly TextBox measuredVolts = new() { Width = 140, Watermark = "Measured volts" };
    private readonly List<Action> commit = new();
    private readonly List<Button> actions = new();
    private readonly StringBuilder logText = new();
    private readonly Button connectButton;
    private readonly Button writeButton;
    private readonly Button readButton;
    private readonly Button resetButton;
    private readonly Button calibrationButton;
    private readonly Button resetCalibrationButton;
    private readonly Button loggingButton;
    private readonly Button refreshButton;
    private Configuration config = new(BbsfwConnection.Controller.BBS02);
    private BbsfwConnection connection;
    private bool busy, hasRead, logging;
    private Func<bool> readDisplayUnits = () => false;
    private readonly Func<string, BbsfwConnection> createConnection;
    private static readonly FilePickerFileType XmlType = new("BBS-FW configuration") { Patterns = ["*.xml"] };
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);

    public MainWindow(Func<string, BbsfwConnection> createConnection = null)
    {
        this.createConnection = createConnection ?? (port => new BbsfwConnection(port));
        Title = "BBS-FW Configuration · macOS / Windows / Linux";
        Width = 1040;
        Height = 800;
        MinWidth = 800;
        MinHeight = 600;
        var root = new DockPanel { Margin = new Thickness(20), LastChildFill = true };
        var header = new StackPanel { Spacing = 12 };
        header.Children.Add(new TextBlock { Text = "BBS-FW Configuration", FontSize = 25, FontWeight = FontWeight.SemiBold });
        header.Children.Add(new TextBlock
        {
            Text = "Connect the programming cable in place of the display. Power the motor from the battery. Close stcgal first.",
            TextWrapping = TextWrapping.Wrap
        });
        var connectionRow = Row();
        refreshButton = ActionButton("Refresh ports", RefreshPortsAsync);
        connectButton = ActionButton("Connect", ConnectAsync);
        connectionRow.Children.Add(ports);
        connectionRow.Children.Add(refreshButton);
        connectionRow.Children.Add(connectButton);
        connectionRow.Children.Add(controller);
        header.Children.Add(connectionRow);
        header.Children.Add(connectionStatus);
        var commands = Row();
        readButton = ActionButton("Read controller", ReadAsync);
        writeButton = ActionButton("Write + verify", WriteAsync);
        resetButton = ActionButton("Reset controller", ResetAsync);
        commands.Children.Add(readButton);
        commands.Children.Add(writeButton);
        commands.Children.Add(ActionButton("Open XML", OpenAsync));
        commands.Children.Add(ActionButton("Save XML", SaveAsync));
        commands.Children.Add(resetButton);
        header.Children.Add(commands);
        header.Margin = new Thickness(0, 0, 0, 16);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        status.Margin = new Thickness(0, 14, 0, 0);
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);
        root.Children.Add(tabs);
        Content = root;

        calibrationButton = ActionButton("Save calibration", () => CalibrateAsync(false));
        resetCalibrationButton = ActionButton("Reset calibration", () => CalibrateAsync(true));
        loggingButton = ActionButton("Start logging", ToggleLoggingAsync);
        controller.SelectionChanged += (_, _) =>
        {
            if (!busy) status.Text = $"Offline target: {controller.SelectedItem}. Values have not been changed.";
        };
        RebuildEditor();
        Opened += async (_, _) => await RunAsync(RefreshPortsAsync);
        Closing += (_, e) =>
        {
            // A write may already be on the wire. Keep the app alive until its
            // acknowledgement/read-back or timeout has completed.
            if (busy) { e.Cancel = true; status.Text = "Wait for the current operation to finish before closing."; }
        };
        Closed += async (_, _) => { if (connection != null) await connection.DisposeAsync(); };
        UpdateActions();
    }

    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private static ScrollViewer Scroll(Control content) => new() { Content = content, Margin = new Thickness(0, 14, 0, 0) };
    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12) };

    private Button ActionButton(string label, Func<Task> action)
    {
        var button = new Button { Content = label };
        button.Click += async (_, _) => await RunAsync(action);
        actions.Add(button);
        return button;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        UpdateActions();
        try { await action(); }
        catch (Exception e) { status.Text = e.Message; }
        finally
        {
            if (connection != null && !connection.IsConnected)
            {
                await connection.DisposeAsync();
                connection = null;
                hasRead = false;
                SetLoggingState(false);
                connectionStatus.Text = "Disconnected · BBS-FW required";
                connectButton.Content = "Connect";
            }
            busy = false;
            UpdateActions();
        }
    }

    private void UpdateActions()
    {
        foreach (var button in actions) button.IsEnabled = !busy;
        bool connected = connection?.IsConnected == true;
        connectButton.Content = connected ? "Disconnect" : "Connect";
        bool writable = connected && connection.ConfigVersion == Configuration.CurrentVersion;
        readButton.IsEnabled = !busy && connected;
        writeButton.IsEnabled = !busy && writable && hasRead;
        resetButton.IsEnabled = !busy && writable;
        calibrationButton.IsEnabled = resetCalibrationButton.IsEnabled = !busy && writable;
        loggingButton.IsEnabled = !busy && connected;
        ports.IsEnabled = refreshButton.IsEnabled = !busy && !connected;
        controller.IsEnabled = !busy && !connected;
        tabs.IsEnabled = !busy;
    }

    private Task RefreshPortsAsync()
    {
        string previous = ports.SelectedItem as string;
        string[] names = BbsfwConnection.GetPortNames();
        ports.ItemsSource = names;
        ports.SelectedItem = names.Contains(previous) ? previous : names.FirstOrDefault();
        status.Text = names.Length == 0 ? "No serial ports found. Connect the USB programming cable, then refresh." : "Select the programming cable's serial port.";
        return Task.CompletedTask;
    }

    private async Task ConnectAsync()
    {
        if (connection?.IsConnected == true)
        {
            await connection.DisposeAsync();
            connection = null;
            hasRead = false;
            SetLoggingState(false);
            connectionStatus.Text = "Disconnected · BBS-FW required";
            connectButton.Content = "Connect";
            return;
        }
        if (ports.SelectedItem is not string port) throw new InvalidOperationException("Select a serial port.");
        if (connection != null) await connection.DisposeAsync();
        hasRead = false;
        connection = createConnection(port);
        var activeConnection = connection;
        connection.EventLog += entry => Dispatcher.UIThread.Post(() =>
        {
            logText.AppendLine($"{entry.Timestamp:HH:mm:ss.fff} [{entry.Level}] {entry.Message}");
            if (logText.Length > 150_000) logText.Remove(0, logText.Length - 100_000);
            log.Text = logText.ToString();
            log.CaretIndex = log.Text.Length;
        });
        connection.Disconnected += reason => Dispatcher.UIThread.Post(() =>
        {
            if (connection != activeConnection) return;
            hasRead = false;
            SetLoggingState(false);
            connectionStatus.Text = "Disconnected";
            status.Text = reason;
            UpdateActions();
        });
        status.Text = "Connecting to BBS-FW… Switch battery power on if it is off. Factory firmware cannot connect here.";
        await connection.ConnectAsync(ConnectTimeout);
        SetLoggingState(connection.LoggingEnabled);
        controller.SelectedItem = connection.ControllerType;
        connectButton.Content = "Disconnect";
        connectionStatus.Text = $"{connection.ControllerType} · firmware {connection.FirmwareVersion} · config v{connection.ConfigVersion}";
        await ReadAsync();
    }

    private async Task ReadAsync()
    {
        config = await connection.ReadConfigurationAsync();
        hasRead = true;
        RebuildEditor();
        status.Text = "Configuration read. Save an XML copy before editing.";
    }

    private Configuration Collect()
    {
        foreach (Action apply in commit) apply();
        ConfigurationRules.ValidateStructure(config);
        return config;
    }

    private async Task WriteAsync()
    {
        if (!hasRead) throw new InvalidOperationException("Read the controller before writing.");
        Configuration candidate = Collect();
        ConfigurationRules.Validate(candidate, connection.ControllerType);
        if (!await ConfirmAsync("Write configuration", $"Write these settings to {connection.ControllerType}?\n\nMaximum current: {candidate.MaxCurrentAmps} A\nBattery maximum: {candidate.MaxBatteryVolts} V\nLow voltage cutoff: {candidate.LowCutoffVolts} V\n\nThis changes controller settings. It does not flash firmware.")) return;
        try { await connection.WriteConfigurationAsync(candidate); }
        catch { hasRead = false; throw; }
        status.Text = "Configuration written and read-back verified.";
    }

    private async Task ResetAsync()
    {
        if (!await ConfirmAsync("Reset configuration", "Restore the controller's BBS-FW default settings? Save your current settings first.")) return;
        await connection.ResetConfigurationAsync();
        await ReadAsync();
        status.Text = "Controller defaults restored and read.";
    }

    private async Task OpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open BBS-FW configuration", FileTypeFilter = [XmlType] });
        if (files.Count == 0) return;
        string path = files[0].TryGetLocalPath() ?? throw new IOException("Select a local XML file.");
        // Preserve the current units selection when opening an old Windows XML
        // file that does not contain that field, including unsaved UI edits.
        var loaded = ConfigurationFile.Load(path, readDisplayUnits());
        config = loaded;
        RebuildEditor();
        status.Text = "XML loaded into the editor. Controller settings have not changed.";
    }

    private async Task SaveAsync()
    {
        Configuration candidate = Collect();
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save BBS-FW configuration", SuggestedFileName = "bbsfw.xml", DefaultExtension = "xml", FileTypeChoices = [XmlType]
        });
        if (file == null) return;
        ConfigurationFile.Save(file.TryGetLocalPath() ?? throw new IOException("Select a local file."), candidate);
        status.Text = "XML configuration saved.";
    }

    private async Task ToggleLoggingAsync()
    {
        await connection.SetLoggingAsync(!logging);
        SetLoggingState(connection.LoggingEnabled);
        status.Text = logging ? "Event logging enabled." : "Event logging disabled.";
    }

    private void SetLoggingState(bool enabled)
    {
        logging = enabled;
        loggingButton.Content = enabled ? "Stop logging" : "Start logging";
    }

    private async Task CalibrateAsync(bool reset)
    {
        float volts = reset ? 0 : float.Parse(measuredVolts.Text ?? "", CultureInfo.InvariantCulture);
        if (!float.IsFinite(volts) || (!reset && volts is < 1 or > 100))
            throw new ArgumentException("Enter a measured voltage between 1 and 100 V.");
        if (!await ConfirmAsync("Battery voltage calibration", reset ? "Reset the saved voltage calibration?" : $"Save voltage calibration using {volts} V?")) return;
        await connection.CalibrateAsync(volts);
        status.Text = "Calibration acknowledged. Enable event logging to check battery voltage readings.";
    }

    private async Task ExportLogAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save event log", SuggestedFileName = "bbsfw.log" });
        if (file == null) return;
        await using var stream = await file.OpenWriteAsync();
        stream.SetLength(0);
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(logText.ToString());
        status.Text = "Event log saved.";
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var dialog = new Window { Title = title, Width = 450, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 16 };
        panel.Children.Add(Note(message));
        var row = Row();
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var confirm = new Button { Content = title };
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) => dialog.Close(true);
        row.Children.Add(cancel);
        row.Children.Add(confirm);
        panel.Children.Add(row);
        dialog.Content = panel;
        return await dialog.ShowDialog<bool>(this);
    }

    private void RebuildEditor()
    {
        foreach (var control in new Control[] { measuredVolts, calibrationButton, resetCalibrationButton, loggingButton, log })
            if (control.Parent is Panel parent) parent.Children.Remove(control);
        commit.Clear();
        var system = new StackPanel { Spacing = 8, MaxWidth = 850, HorizontalAlignment = HorizontalAlignment.Left };
        system.Children.Add(Note("Edit settings in metric units. Display units only affect the controller/display setting. No settings are sent until Write + verify."));
        AddSection(system, "Global", ("MaxCurrentAmps", "Maximum current (A)"), ("CurrentRampAmpsSecond", "Current ramp (A/s)"), ("MaxBatteryVolts", "Maximum battery voltage (V)"), ("LowCutoffVolts", "Low voltage cutoff (V)"), ("MaxSpeedKph", "Maximum speed (km/h)"), ("UseFreedomUnits", "Display imperial units"));
        AddSection(system, "Features", ("UseSpeedSensor", "Speed sensor"), ("UseShiftSensor", "Shift sensor"), ("UsePushWalk", "Push walk"), ("UseTemperatureSensor", "Temperature sensors"), ("LightsMode", "Lights mode"), ("UsePretension", "Pretension"), ("PretensionSpeedCutoffKph", "Pretension cutoff (km/h)"));
        AddSection(system, "Speed sensor", ("WheelSizeInch", "Wheel size (inch)"), ("NumWheelSensorSignals", "Signals per revolution"));
        AddSection(system, "Pedal assist", ("PasStartDelayPulses", "Start delay (pulses)"), ("PasStopDelayMilliseconds", "Stop delay (ms, multiples of 10)"), ("PasKeepCurrentPercent", "Keep current (%)"), ("PasKeepCurrentCadenceRpm", "Keep current cadence (rpm)"));
        AddSection(system, "Throttle", ("ThrottleStartMillivolts", "Start voltage (mV)"), ("ThrottleEndMillivolts", "End voltage (mV)"), ("ThrottleStartPercent", "Start current (%)"), ("ThrottleGlobalSpeedLimit", "Global speed limit"), ("ThrottleGlobalSpeedLimitPercent", "Global speed limit (%)"));
        AddSection(system, "Shift sensor / miscellaneous", ("ShiftInterruptDuration", "Shift interrupt (ms)"), ("ShiftInterruptCurrentThresholdPercent", "Shift current threshold (%)"), ("WalkModeDataDisplay", "Walk mode display"));

        var assist = new StackPanel { Spacing = 10 };
        AddSection(assist, "Operation mode", ("AssistModeSelection", "Mode toggle"), ("AssistStartupLevel", "Startup level (0–9)"));
        assist.Children.Add(Note("PAS: pedal assist. Variable PAS uses the throttle to vary pedal assist. Torque PAS is for TSDZ2 only. Override options apply to throttle with PAS."));
        foreach (var page in new[] { ("Standard", config.StandardAssistLevels), ("Sport", config.SportAssistLevels) })
        {
            assist.Children.Add(new TextBlock { Text = page.Item1, FontSize = 20, Margin = new Thickness(0, 16, 0, 0) });
            for (int i = 0; i < 10; i++)
            {
                var level = page.Item2[i];
                var fields = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
                fields.Children.Add(FieldEditor(level, "Type", "Assist options"));
                fields.Children.Add(FieldEditor(level, "MaxCurrentPercent", "Target current (%)"));
                fields.Children.Add(FieldEditor(level, "MaxThrottlePercent", "Maximum throttle (%)"));
                fields.Children.Add(FieldEditor(level, "MaxCadencePercent", "Maximum cadence (%)"));
                fields.Children.Add(FieldEditor(level, "MaxSpeedPercent", "Maximum speed (%)"));
                fields.Children.Add(FieldEditor(level, "TorqueAmplificationFactor", "Torque amplification (0–25.5)"));
                assist.Children.Add(new Expander { Header = $"Level {i}", Content = fields, HorizontalAlignment = HorizontalAlignment.Stretch });
            }
        }
        var calibration = new StackPanel { Spacing = 12 };
        calibration.Children.Add(Note("Measure battery voltage with a meter, then enter the measured value. Calibration changes the controller's stored voltage measurement correction."));
        calibration.Children.Add(measuredVolts);
        calibration.Children.Add(calibrationButton);
        calibration.Children.Add(resetCalibrationButton);
        var logs = new DockPanel();
        var logCommands = Row();
        logCommands.Margin = new Thickness(0, 0, 0, 12);
        logCommands.Children.Add(loggingButton);
        // These buttons are recreated with the editor; avoid accumulating them in actions.
        var export = new Button { Content = "Save log" };
        export.Click += async (_, _) => await RunAsync(ExportLogAsync);
        logCommands.Children.Add(export);
        DockPanel.SetDock(logCommands, Dock.Top);
        logs.Children.Add(logCommands);
        logs.Children.Add(log);
        tabs.ItemsSource = new[]
        {
            new TabItem { Header = "System", Content = Scroll(system) },
            new TabItem { Header = "Assist levels", Content = Scroll(assist) },
            new TabItem { Header = "Calibration", Content = Scroll(calibration) },
            new TabItem { Header = "Event log", Content = logs }
        };
        tabs.SelectedIndex = 0;
    }

    private void AddSection(StackPanel panel, string heading, params (string Name, string Label)[] fields)
    {
        panel.Children.Add(new TextBlock { Text = heading, FontSize = 18, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 14, 0, 4) });
        foreach (var field in fields) panel.Children.Add(FieldEditor(config, field.Name, field.Label));
    }

    private Control FieldEditor(object target, string name, string label)
    {
        FieldInfo field = target.GetType().GetField(name) ?? throw new MissingFieldException(name);
        object value = field.GetValue(target);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("300,*"), Margin = new Thickness(0, 2) };
        row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        Control editor;
        if (field.FieldType == typeof(bool))
        {
            var check = new CheckBox { IsChecked = (bool)value };
            if (name == nameof(Configuration.UseFreedomUnits))
                readDisplayUnits = () => check.IsChecked == true;
            commit.Add(() => field.SetValue(target, check.IsChecked == true));
            editor = check;
        }
        else if (field.FieldType == typeof(Configuration.AssistFlagsType))
        {
            var flags = new WrapPanel();
            var checks = new List<(Configuration.AssistFlagsType Flag, CheckBox Check)>();
            foreach (var flag in Enum.GetValues<Configuration.AssistFlagsType>().Where(x => x != 0))
            {
                string flagLabel = flag switch
                {
                    Configuration.AssistFlagsType.Pas => "PAS",
                    Configuration.AssistFlagsType.PasVariable => "Variable PAS",
                    Configuration.AssistFlagsType.PasTorque => "Torque PAS (TSDZ2)",
                    Configuration.AssistFlagsType.CadenceOverride => "Throttle cadence override",
                    Configuration.AssistFlagsType.SpeedOverride => "Throttle speed override",
                    _ => flag.ToString()
                };
                var check = new CheckBox { Content = flagLabel, IsChecked = ((Configuration.AssistFlagsType)value).HasFlag(flag), Margin = new Thickness(0, 0, 12, 0) };
                checks.Add((flag, check));
                flags.Children.Add(check);
            }
            // Retain unknown bits when archiving a controller read; strict
            // write validation still rejects them.
            var unknown = (Configuration.AssistFlagsType)((byte)(Configuration.AssistFlagsType)value & 0x80);
            commit.Add(() => field.SetValue(target, checks.Aggregate(unknown, (result, item) => item.Check.IsChecked == true ? result | item.Flag : result)));
            editor = flags;
        }
        else if (field.FieldType.IsEnum)
        {
            var choices = Enum.GetValues(field.FieldType).Cast<object>().ToList();
            if (!choices.Contains(value)) choices.Add(value);
            var choice = new ComboBox { ItemsSource = choices, SelectedItem = value, MinWidth = 180 };
            commit.Add(() => field.SetValue(target, choice.SelectedItem ?? throw new ArgumentException($"Select {label}.")));
            editor = choice;
        }
        else
        {
            var text = new TextBox { Text = Convert.ToString(value, CultureInfo.InvariantCulture), Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
            commit.Add(() =>
            {
                try { field.SetValue(target, Convert.ChangeType(text.Text, field.FieldType, CultureInfo.InvariantCulture)); }
                catch (Exception e) when (e is FormatException or OverflowException or ArgumentException)
                { throw new ArgumentException($"Enter a valid number for {label}."); }
            });
            editor = text;
        }
        Grid.SetColumn(editor, 1);
        row.Children.Add(editor);
        return row;
    }
}
