using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace NarcoNet.Updater.Views;

public enum MessageBoxButtons
{
    OK,
    OKCancel,
    YesNo
}

public enum MessageBoxResult
{
    OK,
    Cancel,
    Yes,
    No
}

public partial class MessageBoxWindow : Window
{
    public MessageBoxResult Result { get; private set; } = MessageBoxResult.Cancel;

    public MessageBoxWindow()
    {
        InitializeComponent();
    }

    private MessageBoxWindow(string title, string message, MessageBoxButtons buttons)
    {
        InitializeComponent();

        TitleText.Text = title;
        MessageText.Text = message;
        CreateButtons(buttons);
    }

    private void CreateButtons(MessageBoxButtons buttons)
    {
        switch (buttons)
        {
            case MessageBoxButtons.OK:
                AddButton("OK", Color.FromRgb(98, 91, 147), MessageBoxResult.OK);
                break;
            case MessageBoxButtons.OKCancel:
                AddButton("OK", Color.FromRgb(98, 91, 147), MessageBoxResult.OK);
                AddButton("CANCEL", Color.FromRgb(136, 81, 73), MessageBoxResult.Cancel);
                break;
            case MessageBoxButtons.YesNo:
                AddButton("YES", Color.FromRgb(76, 175, 80), MessageBoxResult.Yes);
                AddButton("NO", Color.FromRgb(136, 81, 73), MessageBoxResult.No);
                break;
        }
    }

    private void AddButton(string text, Color color, MessageBoxResult result)
    {
        var button = new Button
        {
            Content = text,
            Width = 110,
            Height = 40,
            Background = new SolidColorBrush(color),
            Foreground = Brushes.White,
            FontWeight = FontWeight.Bold,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        button.Click += (_, _) =>
        {
            Result = result;
            Close();
        };

        ButtonPanel.Children.Add(button);
    }

    public static async Task<MessageBoxResult> Show(
        Window owner,
        string message,
        string title,
        MessageBoxButtons buttons = MessageBoxButtons.OK)
    {
        var msgBox = new MessageBoxWindow(title, message, buttons);
        await msgBox.ShowDialog(owner);
        return msgBox.Result;
    }

    public static async Task ShowError(Window owner, string message, string title = "Error")
    {
        await Show(owner, message, title);
    }

    public static async Task ShowWarning(Window owner, string message, string title = "Warning")
    {
        await Show(owner, message, title);
    }

    public static async Task<bool> ShowConfirmation(Window owner, string message, string title = "Confirm")
    {
        return await Show(owner, message, title, MessageBoxButtons.YesNo) == MessageBoxResult.Yes;
    }
}
