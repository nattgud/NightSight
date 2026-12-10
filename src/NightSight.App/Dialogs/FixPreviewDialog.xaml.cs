using System.Windows;
using NightSight.Core.Models;

namespace NightSight.App.Dialogs;

public partial class FixPreviewDialog : Window
{
    public FixPreviewDialog(FixPreview preview)
    {
        InitializeComponent();
        TitleText.Text = preview.Title;
        Items.ItemsSource = preview.Items;
        NoteText.Text = preview.Note ?? "";
        NoteText.Visibility = string.IsNullOrWhiteSpace(preview.Note) ? Visibility.Collapsed : Visibility.Visible;
        AdminRow.Visibility = preview.RequiresAdmin ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Approve_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
