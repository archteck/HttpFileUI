using Avalonia.Data.Converters;
using Avalonia.Media;

namespace HttpFileUI.ViewModels;

public static class Converters
{
    public static readonly IValueConverter WrapIfTrue =
        new FuncValueConverter<bool, TextWrapping>(wrap => wrap ? TextWrapping.Wrap : TextWrapping.NoWrap);
}
