using System.Windows;
using System.Windows.Controls;

namespace TSP.Master;

public class LabelInputDialog : Window
{
    private readonly List<TextBox> _textBoxes = new();
    public List<string> Labels { get; private set; } = new();

    public LabelInputDialog(List<string> filePaths, List<string> defaultLabels)
    {
        Title = "Etykiety sesji w raporcie";
        Width = 480;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;

        var panel = new StackPanel { Margin = new Thickness(20) };

        panel.Children.Add(new TextBlock
        {
            Text = "Podaj krótkie etykiety dla każdej sesji (pojawią się na wykresach):",
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 12),
            TextWrapping = TextWrapping.Wrap
        });

        for (int i = 0; i < filePaths.Count; i++)
        {
            var fileName = System.IO.Path.GetFileName(filePaths[i]);

            panel.Children.Add(new TextBlock
            {
                Text = $"Sesja {i + 1}: {(fileName.Length > 50 ? "…" + fileName[^47..] : fileName)}",
                Foreground = System.Windows.Media.Brushes.Gray,
                FontSize = 10,
                Margin = new Thickness(0, 8, 0, 2)
            });

            var tb = new TextBox
            {
                Text = i < defaultLabels.Count ? defaultLabels[i] : $"Sesja {i + 1}",
                Padding = new Thickness(6, 4, 6, 4),
                FontSize = 13
            };
            _textBoxes.Add(tb);
            panel.Children.Add(tb);
        }

        panel.Children.Add(new Separator { Margin = new Thickness(0, 16, 0, 12) });

        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var btnOk = new Button
        {
            Content = "Generuj raport",
            Padding = new Thickness(16, 6, 16, 6),
            Margin = new Thickness(0, 0, 8, 0),
            Background = System.Windows.Media.Brushes.Green,
            Foreground = System.Windows.Media.Brushes.White,
            FontWeight = FontWeights.Bold,
            IsDefault = true
        };
        btnOk.Click += (_, _) =>
        {
            Labels = _textBoxes.Select(tb => tb.Text.Trim()).ToList();
            DialogResult = true;
        };

        var btnCancel = new Button
        {
            Content = "Anuluj",
            Padding = new Thickness(12, 6, 12, 6),
            IsCancel = true
        };

        btnPanel.Children.Add(btnOk);
        btnPanel.Children.Add(btnCancel);
        panel.Children.Add(btnPanel);

        Content = panel;
    }
}