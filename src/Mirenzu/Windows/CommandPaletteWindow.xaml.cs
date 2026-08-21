using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace Mirenzu.Windows
{
    public class PaletteEntry
    {
        public string Icon { get; set; }
        public string Label { get; set; }
        public string Detail { get; set; }
        public string Badge { get; set; }
        public Action Action { get; set; }
    }

    /// <summary>Ctrl+K palette: type-to-filter cameras, saved views and commands.</summary>
    public partial class CommandPaletteWindow : Window
    {
        private readonly List<PaletteEntry> _entries;
        private bool _closing;

        public CommandPaletteWindow(IEnumerable<PaletteEntry> entries)
        {
            InitializeComponent();
            _entries = entries.ToList();
            Loaded += (s, e) => { _queryBox.Focus(); Filter(); };
            Closing += (s, e) => _closing = true;
        }

        private void SafeClose()
        {
            if (_closing)
                return;
            _closing = true;
            Close();
        }

        private void Filter()
        {
            string q = _queryBox.Text?.Trim() ?? "";
            IEnumerable<PaletteEntry> matches = string.IsNullOrEmpty(q)
                ? _entries
                : _entries.Where(en => en.Label.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                       (en.Detail?.IndexOf(q, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0)
                          .OrderByDescending(en => en.Label.StartsWith(q, StringComparison.OrdinalIgnoreCase));
            _resultsList.ItemsSource = matches.Take(40).ToList();
            if (_resultsList.Items.Count > 0)
                _resultsList.SelectedIndex = 0;
        }

        private void QueryChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => Filter();

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    SafeClose();
                    e.Handled = true;
                    break;
                case Key.Down:
                    if (_resultsList.SelectedIndex < _resultsList.Items.Count - 1)
                        _resultsList.SelectedIndex++;
                    _resultsList.ScrollIntoView(_resultsList.SelectedItem);
                    e.Handled = true;
                    break;
                case Key.Up:
                    if (_resultsList.SelectedIndex > 0)
                        _resultsList.SelectedIndex--;
                    _resultsList.ScrollIntoView(_resultsList.SelectedItem);
                    e.Handled = true;
                    break;
                case Key.Enter:
                    Execute(_resultsList.SelectedItem as PaletteEntry);
                    e.Handled = true;
                    break;
            }
        }

        private void ResultClicked(object sender, MouseButtonEventArgs e)
        {
            Execute(_resultsList.SelectedItem as PaletteEntry);
        }

        private void Execute(PaletteEntry entry)
        {
            if (entry == null)
                return;
            SafeClose();
            entry.Action?.Invoke();
        }

        private void OnDeactivated(object sender, EventArgs e) => SafeClose();
    }
}
