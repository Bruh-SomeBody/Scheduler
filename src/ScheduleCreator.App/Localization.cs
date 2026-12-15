using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;

namespace ScheduleCreator.App;

/// <summary>Переводимая строка, обновляется при смене языка.</summary>
public sealed class LocItem : INotifyPropertyChanged
{
    private static readonly Dictionary<string, LocItem> Cache = new();

    static LocItem()
    {
        L.LanguageChanged += () =>
        {
            foreach (var item in Cache.Values)
                item.PropertyChanged?.Invoke(item, new PropertyChangedEventArgs(nameof(Value)));
        };
    }

    private readonly string key;
    private LocItem(string key) => this.key = key;

    public string Value => L.T(key);

    public event PropertyChangedEventHandler? PropertyChanged;

    public static LocItem Get(string key)
    {
        if (!Cache.TryGetValue(key, out var item)) Cache[key] = item = new LocItem(key);
        return item;
    }
}

/// <summary>Разметка XAML: Text="{l:T 'Русский текст'}".</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension : MarkupExtension
{
    public TExtension() { }
    public TExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding(nameof(LocItem.Value)) { Source = LocItem.Get(Key), Mode = BindingMode.OneWay };
        return binding.ProvideValue(serviceProvider);
    }
}
