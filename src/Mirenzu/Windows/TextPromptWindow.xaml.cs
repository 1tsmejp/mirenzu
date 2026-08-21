using System.Windows;

namespace Mirenzu.Windows
{
    public partial class TextPromptWindow : Window
    {
        public string Value => _valueBox.Text;

        public TextPromptWindow(string title, string prompt, string initialValue = "")
        {
            InitializeComponent();
            Title = title;
            _promptText.Text = prompt;
            _valueBox.Text = initialValue;
            Loaded += (s, e) => { _valueBox.Focus(); _valueBox.SelectAll(); };
        }

        private void OkClicked(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }
    }
}
