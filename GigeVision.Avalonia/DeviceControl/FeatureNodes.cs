using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GenICam;
using System.Collections.ObjectModel;
using System.Globalization;

namespace GigeVision.Avalonia.DeviceControl
{
    /// <summary>
    /// One GenICam node shown by the device control panel
    /// </summary>
    public abstract partial class FeatureNode : ObservableObject
    {
        protected FeatureNode(ICategory category)
        {
            Category = category;
            var properties = category.CategoryProperties;
            Name = properties?.Name ?? "?";
            ToolTip = properties?.ToolTip ?? string.Empty;
            Description = string.IsNullOrWhiteSpace(properties?.Description) ? ToolTip : properties!.Description;
            Visibility = properties?.Visibility ?? GenVisibility.Beginner;
            AccessMode = FindAccessMode(category.PValue);
        }

        public ICategory Category { get; }

        public string Name { get; }

        public string ToolTip { get; }

        public string Description { get; }

        public GenVisibility Visibility { get; }

        /// <summary>RW, RO, WO... from the register behind the feature</summary>
        public GenAccessMode AccessMode { get; }

        public virtual string Kind => GetType().Name.Replace("Feature", string.Empty);

        public bool IsReadOnly => AccessMode is GenAccessMode.RO or GenAccessMode.NA or GenAccessMode.NI;

        public bool IsWritable => !IsReadOnly;

        public ObservableCollection<FeatureNode> Children { get; } = new();

        /// <summary>Children that pass the current filter</summary>
        public ObservableCollection<FeatureNode> VisibleChildren { get; } = new();

        [ObservableProperty]
        private bool isExpanded = true;

        [ObservableProperty]
        private string? error;

        [ObservableProperty]
        private bool isBusy;

        [ObservableProperty]
        private string registerAddress = string.Empty;

        /// <summary>Raised after a successful write (other features may depend on this one)</summary>
        public event EventHandler? ValueWritten;

        /// <summary>Reads the value from the camera</summary>
        public async Task RefreshAsync()
        {
            if (AccessMode == GenAccessMode.WO) return;
            IsBusy = true;
            try
            {
                await ReadAsync().ConfigureAwait(true);
                Error = null;
                if (string.IsNullOrEmpty(RegisterAddress) && Category.PValue is IRegister register)
                {
                    var address = await register.GetAddressAsync().ConfigureAwait(true);
                    if (address is long value)
                    {
                        RegisterAddress = $"0x{value:X8} ({register.GetLength()} bytes)";
                    }
                }
            }
            catch (Exception ex)
            {
                Error = Shorten(ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        protected abstract Task ReadAsync();

        /// <summary>Runs a write and reports the device answer</summary>
        protected async Task WriteAsync(Func<Task<IReplyPacket?>> write)
        {
            IsBusy = true;
            try
            {
                var reply = await write().ConfigureAwait(true);
                if (reply is GigeVision.Core.Models.GvcpReply gvcp && !gvcp.IsSuccess)
                {
                    Error = $"Write failed: {gvcp.Status}";
                }
                else
                {
                    Error = null;
                    ValueWritten?.Invoke(this, EventArgs.Empty);
                }
                if (AccessMode != GenAccessMode.WO)
                {
                    await ReadAsync().ConfigureAwait(true);
                }
            }
            catch (Exception ex)
            {
                Error = Shorten(ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        public bool Matches(string search) =>
            Name.Contains(search, StringComparison.OrdinalIgnoreCase) || ToolTip.Contains(search, StringComparison.OrdinalIgnoreCase);

        private static GenAccessMode FindAccessMode(IPValue? value)
        {
            switch (value)
            {
                case IRegister register:
                    return register.AccessMode;
                case GenStringReg stringReg:
                    return stringReg.AccessMode;
                case ICategory nested when nested.PValue != null && !ReferenceEquals(nested.PValue, value):
                    return FindAccessMode(nested.PValue);
                case null:
                    return GenAccessMode.RW;
                default:
                    // Formula (SwissKnife, converter...): computed by the host, read only unless it has a register behind
                    return value is IMathematical ? GenAccessMode.RO : GenAccessMode.RW;
            }
        }

        private static string Shorten(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return ex.Message;
        }
    }

    public sealed class CategoryNode : FeatureNode
    {
        public CategoryNode(ICategory category) : base(category)
        {
        }

        public override string Kind => "Category";

        protected override Task ReadAsync() => Task.CompletedTask;
    }

    public sealed partial class IntegerFeature : FeatureNode
    {
        private readonly IInteger integer;

        public IntegerFeature(ICategory category, IInteger integer) : base(category)
        {
            this.integer = integer;
            Unit = SafeGet(() => integer.GetUnit()) ?? string.Empty;
            Increment = SafeGet(() => integer.GetIncrement()) ?? 1;
        }

        [ObservableProperty]
        private long value;

        [ObservableProperty]
        private long minimum;

        [ObservableProperty]
        private long maximum = long.MaxValue;

        [ObservableProperty]
        private bool showHex;

        public string Unit { get; }

        public long Increment { get; }

        public string Range => Maximum == long.MaxValue ? $"min {Minimum}" : $"{Minimum} .. {Maximum}{(Increment > 1 ? $" step {Increment}" : string.Empty)}";

        public string HexValue => $"0x{Value:X}";

        partial void OnValueChanged(long value) => OnPropertyChanged(nameof(HexValue));

        partial void OnMinimumChanged(long value) => OnPropertyChanged(nameof(Range));

        partial void OnMaximumChanged(long value) => OnPropertyChanged(nameof(Range));

        protected override async Task ReadAsync()
        {
            Value = await integer.GetValueAsync().ConfigureAwait(true) ?? 0;
            try
            {
                Minimum = await integer.GetMinAsync().ConfigureAwait(true);
                Maximum = await integer.GetMaxAsync().ConfigureAwait(true);
            }
            catch (Exception)
            {
            }
        }

        [RelayCommand]
        private Task Apply(long? newValue)
        {
            long target = newValue ?? Value;
            if (Increment > 1)
            {
                target = Minimum + ((target - Minimum) / Increment * Increment);
            }
            return WriteAsync(async () => await integer.SetValueAsync(target).ConfigureAwait(true));
        }

        private static T? SafeGet<T>(Func<T?> get)
        {
            try
            {
                return get();
            }
            catch (Exception)
            {
                return default;
            }
        }
    }

    public sealed partial class FloatFeature : FeatureNode
    {
        private readonly GenFloat genFloat;

        public FloatFeature(ICategory category, GenFloat genFloat) : base(category)
        {
            this.genFloat = genFloat;
            Unit = genFloat.Unit ?? string.Empty;
        }

        [ObservableProperty]
        private double value;

        [ObservableProperty]
        private double minimum;

        [ObservableProperty]
        private double maximum;

        public string Unit { get; }

        public string Range => $"{Minimum.ToString("G6", CultureInfo.CurrentCulture)} .. {Maximum.ToString("G6", CultureInfo.CurrentCulture)} {Unit}".Trim();

        partial void OnMinimumChanged(double value) => OnPropertyChanged(nameof(Range));

        partial void OnMaximumChanged(double value) => OnPropertyChanged(nameof(Range));

        protected override async Task ReadAsync()
        {
            Value = await genFloat.GetFloatValueAsync().ConfigureAwait(true) ?? double.NaN;
            try
            {
                Minimum = await genFloat.GetMinAsync().ConfigureAwait(true);
                Maximum = await genFloat.GetMaxAsync().ConfigureAwait(true);
            }
            catch (Exception)
            {
            }
        }

        [RelayCommand]
        private Task Apply(double? newValue)
        {
            double target = newValue ?? Value;
            return WriteAsync(async () => await genFloat.SetFloatValueAsync(target).ConfigureAwait(true));
        }
    }

    public sealed partial class EnumerationFeature : FeatureNode
    {
        private readonly GenEnumeration enumeration;
        private bool updating;

        public EnumerationFeature(ICategory category, GenEnumeration enumeration) : base(category)
        {
            this.enumeration = enumeration;
            Entries = enumeration.Entries?.Keys.ToList() ?? new List<string>();
        }

        public IReadOnlyList<string> Entries { get; }

        [ObservableProperty]
        private string? selectedEntry;

        partial void OnSelectedEntryChanged(string? value)
        {
            if (updating || value == null || IsReadOnly) return;
            if (enumeration.Entries.TryGetValue(value, out var entry))
            {
                _ = WriteAsync(async () => await enumeration.SetValueAsync(entry.Value).ConfigureAwait(true));
            }
        }

        protected override async Task ReadAsync()
        {
            long current = await enumeration.GetValueAsync().ConfigureAwait(true);
            updating = true;
            try
            {
                SelectedEntry = enumeration.Entries.FirstOrDefault(e => e.Value.Value == current).Key ?? $"0x{current:X}";
            }
            finally
            {
                updating = false;
            }
        }
    }

    public sealed partial class BooleanFeature : FeatureNode
    {
        private readonly GenBoolean boolean;
        private bool updating;

        public BooleanFeature(ICategory category, GenBoolean boolean) : base(category)
        {
            this.boolean = boolean;
        }

        [ObservableProperty]
        private bool value;

        partial void OnValueChanged(bool value)
        {
            if (updating || IsReadOnly) return;
            _ = WriteAsync(async () => await boolean.SetValueAsync(value).ConfigureAwait(true));
        }

        protected override async Task ReadAsync()
        {
            bool current = await boolean.GetValueAsync().ConfigureAwait(true);
            updating = true;
            try
            {
                Value = current;
            }
            finally
            {
                updating = false;
            }
        }
    }

    public sealed partial class CommandFeature : FeatureNode
    {
        private readonly GenCommand command;

        public CommandFeature(ICategory category, GenCommand command) : base(category)
        {
            this.command = command;
        }

        protected override Task ReadAsync() => Task.CompletedTask;

        [RelayCommand]
        private Task Execute() => WriteAsync(async () => await command.Execute().ConfigureAwait(true));
    }

    public sealed partial class StringFeature : FeatureNode
    {
        private readonly IString text;

        public StringFeature(ICategory category, IString text) : base(category)
        {
            this.text = text;
        }

        [ObservableProperty]
        private string value = string.Empty;

        protected override async Task ReadAsync()
        {
            Value = (await text.GetValueAsync().ConfigureAwait(true) ?? string.Empty).TrimEnd('\0');
        }

        [RelayCommand]
        private Task Apply(string? newValue) => WriteAsync(async () => await text.SetValueAsync(newValue ?? Value).ConfigureAwait(true));
    }

    /// <summary>Node type the panel does not know: shown with its raw value</summary>
    public sealed partial class RawFeature : FeatureNode
    {
        public RawFeature(ICategory category) : base(category)
        {
        }

        [ObservableProperty]
        private string value = string.Empty;

        protected override async Task ReadAsync()
        {
            if (Category.PValue != null)
            {
                Value = (await Category.PValue.GetValueAsync().ConfigureAwait(true))?.ToString() ?? string.Empty;
            }
        }
    }
}
