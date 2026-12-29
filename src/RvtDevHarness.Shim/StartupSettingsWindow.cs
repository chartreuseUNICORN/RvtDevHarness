using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The "Startup Settings" form: one checkbox per setting, OK and Cancel. All unchecked is the defaults. It is a view only: the
    /// values and the save are <see cref="StartupSettingsForm"/>'s. A failed save keeps the form open with the
    /// reason on it, never in a second dialog.
    ///
    /// The one modal window in the shim. <c>EditStartupSettingsCommand</c> holds the work-item slot while it is
    /// open, so requests get an immediate <c>busy</c> and no harness run happens behind it.
    /// </summary>
    internal sealed class StartupSettingsWindow : Window
    {
        private readonly string _localAppData;
        private readonly CheckBox _gateOpen;
        private readonly CheckBox _savesAllowed;
        private readonly CheckBox _mcpOn;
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
            body.Children.Add(Text("When Revit starts:", 12));

            _gateOpen = AddSetting(body, "Open the transaction gate (agents can change the model)", form.TransactionGateOpen);
            _savesAllowed = AddSetting(body, "Allow save and sync (agents can save and sync the model)", !form.SaveSyncGuardActive);
            _mcpOn = AddSetting(body, "Start the MCP server", form.McpAutoStart);

            body.Children.Add(Text("OK applies from the next Revit start. This session does not change.", 12));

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

        private static CheckBox AddSetting(Panel body, string text, bool isChecked)
        {
            var box = new CheckBox { Content = text, IsChecked = isChecked, Margin = new Thickness(0, 0, 0, 12) };
            body.Children.Add(box);
            return box;
        }

        private static TextBlock Text(string text, double below) =>
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, below) };
    }
}
