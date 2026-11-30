using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

internal static class DesktopBoundDraftsFixture
{
    [STAThread]
    private static void Main(string[] arguments)
    {
        var application = new Application();
        var window = new Window { Title = "Oliver drafts fixture", Width = 420, Height = 240,
            WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var directory = arguments[0];
        var claude = arguments.Length > 1;
        var state = new FixtureState(window, directory);
        state.ShowComposer(claude ? "Chat input" : "Message @Someone Else");
        if (!claude) window.PreviewKeyDown += (sender, key) =>
        {
            if (key.Key != Key.K || Keyboard.Modifiers != ModifierKeys.Control) return;
            key.Handled = true;
            state.ShowPicker();
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (sender, args) =>
        {
            var move = Path.Combine(directory, "move.txt");
            if (!File.Exists(move)) return;
            File.Delete(move);
            state.ShowComposer("Message @Someone Else");
            File.WriteAllText(Path.Combine(directory, "moved.txt"), "ready");
        };
        timer.Start();
        window.Loaded += (sender, args) => window.Activate();
        application.Run(window);
    }

    private sealed class FixtureState
    {
        private readonly Window window;
        private readonly string directory;

        internal FixtureState(Window window, string directory) { this.window = window; this.directory = directory; }

        internal void ShowComposer(string label)
        {
            var draft = new TextBox { AcceptsReturn = true, Height = 80, Margin = new Thickness(20) };
            AutomationProperties.SetName(draft, label);
            draft.TextChanged += (sender, args) => File.WriteAllText(Path.Combine(directory, "receipt.txt"), draft.Text);
            window.Content = draft;
            draft.Focus();
        }

        internal void ShowPicker()
        {
            var box = new GroupBox { Header = "Quick Switcher", Margin = new Thickness(20) };
            AutomationProperties.SetName(box, "Quick Switcher");
            var stack = new StackPanel();
            var input = new TextBox();
            AutomationProperties.SetName(input, "Where would you like to go?");
            var match = new Button { Content = "FixtureFalcon, Direct Message", Visibility = Visibility.Collapsed };
            var different = new Button { Content = "FixtureFalcon-old", Visibility = Visibility.Collapsed };
            input.TextChanged += (sender, args) =>
            {
                match.Visibility = different.Visibility = input.Text == "@FixtureFalcon" ? Visibility.Visible : Visibility.Collapsed;
            };
            match.Click += (sender, args) => ShowComposer("Message @FixtureFalcon");
            different.Click += (sender, args) => ShowComposer("Message @FixtureFalcon-old");
            stack.Children.Add(input);
            stack.Children.Add(match);
            stack.Children.Add(different);
            box.Content = stack;
            window.Content = box;
            input.Focus();
        }
    }
}
