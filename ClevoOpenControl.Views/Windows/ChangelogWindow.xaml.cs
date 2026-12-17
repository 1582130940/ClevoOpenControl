using System.Windows;
using ClevoOpenControl.Controls;
using ClevoOpenControl.Services;

using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace ClevoOpenControl.Views;

public partial class ChangelogWindow : FluentWindow
{
    public ChangelogWindow()
    {
        InitializeComponent();
        Title = DialogTitleBar.Title = AppServices.Loc["Changelog.Title"];
        CloseButton.Content = AppServices.Loc["Common.OK"];
        ChangelogViewer.Document = MarkdownRenderer.Render(ChangelogService.LoadBuiltIn());
    }

    public void ShowForOwner(Window? owner)
    {
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        Show();
        Activate();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
