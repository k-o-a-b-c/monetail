using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Monetail.WinUI.Input;

internal static class SingleLineTextPaste
{
    internal static void Attach(TextBox textBox)
    {
        var request = 0;
        textBox.Paste += async (_, args) =>
        {
            var currentRequest = ++request;
            try
            {
                var clipboard = Clipboard.GetContent();
                if (!clipboard.Contains(StandardDataFormats.Text))
                    return;

                var original = textBox.Text;
                var start = textBox.SelectionStart;
                var length = textBox.SelectionLength;
                args.Handled = true;

                var text = await clipboard.GetTextAsync();
                if (request != currentRequest || !textBox.IsLoaded || textBox.IsReadOnly ||
                    textBox.FocusState == FocusState.Unfocused || textBox.Text != original ||
                    textBox.SelectionStart != start || textBox.SelectionLength != length)
                    return;

                // Unmodified fragments, including spaces, are validated at save time.
                var fragment = string.Concat(text.Where(character =>
                    character is not ('\r' or '\n' or '\v' or '\f' or '\u0085' or '\u2028' or '\u2029')));
                textBox.SelectedText = fragment;
                textBox.Select(start + fragment.Length, 0);
            }
            catch (Exception error) when (error is COMException or UnauthorizedAccessException)
            {
                // The clipboard may have changed or become unavailable while reading it.
            }
        };
    }
}
