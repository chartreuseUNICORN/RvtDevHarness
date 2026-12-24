using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The "Startup Settings" form: one pair of radio buttons per setting, OK and Cancel. It is a view only: the
    /// values and the save are <see cref="StartupSettingsForm"/>'s. A failed save keeps the form open with the
    /// reason on it, never in a second dialog.
    ///
    /// The one modal window in the shim. <c>EditStartupSettingsCommand</c> holds the work-item slot while it is
    /// open, so requests get an immediate <c>busy</c> and no harness run happens behind it.
    /// </summary>
    internal sealed class StartupSettingsWindow : Window
    {
        private readonly string _localAppData;
        private readonly RadioButton _gateOpen;
        private readonly RadioButton _savesAllowed;
        private readonly RadioButton _mcpOn;
        private readonly TextBlock _message;

        internal StartupSettingsWindow(string localAppData, StartupSettingsForm form, IntPtr owner)
        {
            _localAppData = localAppData;

            Title = "RvtDevHarness Startup Settings";
            Width = 440;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Background = SystemColors.ControlBrush;
            Foreground = SystemColors.ControlTextBrush;
            WindowStartupLocation = owner == IntPtr.Zero ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            if (owner != IntPtr.Zero)
            {
                new WindowInteropHelper(this).Owner = owner;
            }

            var body = new StackPanel { Margin = new Thickness(16) };
            body.Children.Add(Text("These apply the next time Revit starts. This session does not change.", 12));

            _gateOpen = AddSetting(body, "Transaction gate", "Closed (default)", "Open: agents can change the model without a click", form.TransactionGateOpen);
            _savesAllowed = AddSetting(body, "Save and sync", "Blocked (default)", "Allowed: agents can save and sync the model", !form.SaveSyncGuardActive);
            _mcpOn = AddSetting(body, "MCP server", "Off (default)", "Start with Revit", form.McpAutoStart);

            _message = Text(string.Empty, 12);
            _message.FontWeight = FontWeights.SemiBold;
            ShowMessage(form.Notice);
            body.Children.Add(_message);

            var ok = new Button { Content = "OK", IsDefault = true, Width = 80, Margin = new Thickness(0, 0, 8, 0) };
            ok.Click += OnOk;
            var cancel = new Button { Content = "Cancel", IsCancel = true, Width = 80 };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            body.Children.Add(buttons);

            Content = body;
        }

        private void OnOk(object sender, RoutedEventArgs e)
        {
            // An exception out of a WPF handler would reach Revit's message loop.
            try
            {
                var problem = StartupSettingsForm.Save(
                    _localAppData,
                    gateOpen: _gateOpen.IsChecked == true,
                    guardActive: _savesAllowed.IsChecked != true,
                    mcpAutoStart: _mcpOn.IsChecked == true,
                    line => ShimLog.Info(line),
                    (line, ex) => ShimLog.Error(line, ex));
                if (problem.Length == 0)
                {
                    DialogResult = true;
                    return;
                }

                ShowMessage(problem);
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("StartupSettingsWindow: OK failed unexpectedly.", ex); } catch { /* ignore */ }
            }
        }

        private void ShowMessage(string text)
        {
            _message.Text = text;
            _message.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Adds one titled pair of radio buttons and returns the second, non-default one.</summary>
        private static RadioButton AddSetting(Panel body, string title, string defaultText, string otherText, bool otherSelected)
        {
            var usual = new RadioButton { Content = defaultText, GroupName = title, IsChecked = !otherSelected, Margin = new Thickness(0, 0, 0, 6) };
            var other = new RadioButton { Content = otherText, GroupName = title, IsChecked = otherSelected };
            var choices = new StackPanel { Margin = new Thickness(8) };
            choices.Children.Add(usual);
            choices.Children.Add(other);
            body.Children.Add(new GroupBox { Header = title, Content = choices, Margin = new Thickness(0, 0, 0, 12) });
            return other;
        }

        private static TextBlock Text(string text, double below) =>
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, below) };
    }
}
