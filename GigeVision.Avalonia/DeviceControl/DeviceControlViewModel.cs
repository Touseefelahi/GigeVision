using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GenICam;
using GigeVision.Core.Enums;
using GigeVision.Core.Interfaces;
using System.Collections.ObjectModel;
using System.Globalization;

namespace GigeVision.Avalonia.DeviceControl
{
    /// <summary>
    /// Every feature of the camera XML as a tree with editors, plus raw access to any register address
    /// </summary>
    public sealed partial class DeviceControlViewModel : ObservableObject
    {
        private readonly List<FeatureNode> allFeatures = new();

        public DeviceControlViewModel(IGvcp gvcp)
        {
            Gvcp = gvcp;
            foreach (GvcpRegister register in Enum.GetValues<GvcpRegister>().Distinct())
            {
#pragma warning disable CS0618 // vendor specific addresses are listed in the enum but are not bootstrap registers
                if (typeof(GvcpRegister).GetField(register.ToString())?.GetCustomAttributes(typeof(ObsoleteAttribute), false).Length > 0) continue;
#pragma warning restore CS0618
                Registers.Add(new RegisterRow(this, register.ToString(), (uint)register));
            }
        }

        public IGvcp Gvcp { get; }

        /// <summary>Top level categories (filtered)</summary>
        public ObservableCollection<FeatureNode> Roots { get; } = new();

        /// <summary>Bootstrap registers of the GigE Vision standard</summary>
        public ObservableCollection<RegisterRow> Registers { get; } = new();

        public IReadOnlyList<GenVisibility> VisibilityLevels { get; } = new[] { GenVisibility.Beginner, GenVisibility.Expert, GenVisibility.Guru };

        [ObservableProperty]
        private GenVisibility visibilityLevel = GenVisibility.Guru;

        [ObservableProperty]
        private string searchText = string.Empty;

        [ObservableProperty]
        private FeatureNode? selectedFeature;

        [ObservableProperty]
        private bool isLoading;

        [ObservableProperty]
        private string status = "Not loaded";

        [ObservableProperty]
        private string rawAddress = "0x0A00";

        [ObservableProperty]
        private string rawValue = string.Empty;

        [ObservableProperty]
        private string rawStatus = string.Empty;

        public int FeatureCount => allFeatures.Count(f => f is not CategoryNode);

        partial void OnVisibilityLevelChanged(GenVisibility value) => ApplyFilter();

        partial void OnSearchTextChanged(string value) => ApplyFilter();

        /// <summary>Reads the camera XML, builds the tree and reads every value</summary>
        [RelayCommand]
        public async Task LoadAsync()
        {
            if (IsLoading) return;
            IsLoading = true;
            Status = "Reading the camera XML...";
            try
            {
                await Gvcp.ReadAllRegisterAddressFromCameraAsync().ConfigureAwait(true);
                var categories = Gvcp.CategoryDictionary ?? new List<ICategory>();
                allFeatures.Clear();
                var roots = new List<FeatureNode>();
                foreach (var category in categories)
                {
                    // The XML root category only groups the real ones
                    if (category.CategoryProperties?.Name == "Root" && category.PFeatures != null)
                    {
                        roots.AddRange(category.PFeatures.Where(c => c != null).Select(c => Build(c, 0)));
                    }
                    else if (category != null)
                    {
                        roots.Add(Build(category, 0));
                    }
                }
                allRoots = roots;
                ApplyFilter();
                OnPropertyChanged(nameof(FeatureCount));
                Status = $"{FeatureCount} features, reading values...";
                await RefreshAllAsync().ConfigureAwait(true);
                await RefreshRegistersAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Status = $"Could not load the features: {ex.Message}";
            }
            finally
            {
                IsLoading = false;
            }
        }

        private List<FeatureNode> allRoots = new();

        /// <summary>Reads every feature value again</summary>
        [RelayCommand]
        public async Task RefreshAllAsync()
        {
            int errors = 0;
            foreach (var feature in allFeatures.Where(f => f is not CategoryNode).ToList())
            {
                await feature.RefreshAsync().ConfigureAwait(true);
                if (feature.Error != null) errors++;
            }
            Status = errors == 0 ? $"{FeatureCount} features" : $"{FeatureCount} features, {errors} could not be read";
        }

        [RelayCommand]
        public async Task RefreshRegistersAsync()
        {
            foreach (var row in Registers)
            {
                await row.ReadAsync().ConfigureAwait(true);
            }
        }

        [RelayCommand]
        private async Task ReadRaw()
        {
            if (!TryParseNumber(RawAddress, out uint address))
            {
                RawStatus = "Address is not a number";
                return;
            }
            var reply = await Gvcp.ReadRegistersAsync(address).ConfigureAwait(true);
            RawValue = reply.IsSuccess ? $"0x{reply.RegisterValue:X8}" : string.Empty;
            RawStatus = reply.IsSuccess ? $"{reply.RegisterValue} ({FormatAscii(reply.RegisterValue)})" : reply.Status.ToString();
        }

        [RelayCommand]
        private async Task WriteRaw()
        {
            if (!TryParseNumber(RawAddress, out uint address) || !TryParseNumber(RawValue, out uint value))
            {
                RawStatus = "Address and value must be numbers (decimal or 0x hex)";
                return;
            }
            var reply = await Gvcp.WriteRegistersAsync(new[] { address }, new[] { value }).ConfigureAwait(true);
            RawStatus = reply.IsSuccess ? "Written" : reply.Status.ToString();
        }

        [RelayCommand]
        private async Task ToggleControl()
        {
            if (Gvcp.IsInControl)
            {
                await Gvcp.LeaveControl().ConfigureAwait(true);
            }
            else if (!await Gvcp.TakeControl(true).ConfigureAwait(true))
            {
                Status = "Another application controls the camera";
            }
            OnPropertyChanged(nameof(IsInControl));
        }

        public bool IsInControl => Gvcp.IsInControl;

        /// <summary>Updates <see cref="IsInControl"/> (call it from a timer: streaming takes and releases the control too)</summary>
        public void RefreshControlState() => OnPropertyChanged(nameof(IsInControl));

        internal static bool TryParseNumber(string? text, out uint value)
        {
            text = text?.Trim() ?? string.Empty;
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                return uint.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
            }
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long signed) && signed >= int.MinValue && signed <= uint.MaxValue)
            {
                value = unchecked((uint)signed);
                return true;
            }
            value = 0;
            return false;
        }

        internal static string FormatAscii(uint value)
        {
            Span<char> chars = stackalloc char[4];
            for (int i = 0; i < 4; i++)
            {
                byte b = (byte)(value >> (24 - (8 * i)));
                chars[i] = b >= 32 && b < 127 ? (char)b : '.';
            }
            return new string(chars);
        }

        private FeatureNode Build(ICategory category, int depth)
        {
            FeatureNode node = category switch
            {
                GenFloat genFloat => new FloatFeature(category, genFloat),
                GenEnumeration enumeration => new EnumerationFeature(category, enumeration),
                GenBoolean boolean => new BooleanFeature(category, boolean),
                GenCommand command => new CommandFeature(category, command),
                IString text => new StringFeature(category, text),
                IInteger integer => new IntegerFeature(category, integer),
                _ when category.PFeatures != null && category.PFeatures.Count > 0 => new CategoryNode(category),
                _ when category.PValue == null => new CategoryNode(category),
                _ => new RawFeature(category),
            };
            node.ValueWritten += OnValueWritten;
            allFeatures.Add(node);
            if (category.PFeatures != null && depth < 16)
            {
                foreach (var child in category.PFeatures.Where(c => c != null))
                {
                    node.Children.Add(Build(child, depth + 1));
                }
            }
            return node;
        }

        private async void OnValueWritten(object? sender, EventArgs e)
        {
            // Many features depend on others (Width max on OffsetX, PayloadSize on the format...): refresh the visible ones
            OnPropertyChanged(nameof(IsInControl));
            foreach (var feature in allFeatures.Where(f => f != sender && f is not CategoryNode && f is not CommandFeature && IsShown(f)).ToList())
            {
                await feature.RefreshAsync().ConfigureAwait(true);
            }
        }

        private bool IsShown(FeatureNode node) => node.Visibility <= VisibilityLevel && (string.IsNullOrWhiteSpace(SearchText) || node.Matches(SearchText.Trim()));

        private void ApplyFilter()
        {
            Roots.Clear();
            foreach (var root in allRoots)
            {
                if (Filter(root))
                {
                    Roots.Add(root);
                }
            }
        }

        private bool Filter(FeatureNode node)
        {
            node.VisibleChildren.Clear();
            bool anyChild = false;
            foreach (var child in node.Children)
            {
                if (Filter(child))
                {
                    node.VisibleChildren.Add(child);
                    anyChild = true;
                }
            }
            if (node.Visibility == GenVisibility.Invisible || node.Visibility > VisibilityLevel)
            {
                return false;
            }
            if (node is CategoryNode)
            {
                return anyChild;
            }
            return string.IsNullOrWhiteSpace(SearchText) || node.Matches(SearchText.Trim());
        }
    }

    /// <summary>One bootstrap register in the raw register table</summary>
    public sealed partial class RegisterRow : ObservableObject
    {
        private readonly DeviceControlViewModel owner;

        public RegisterRow(DeviceControlViewModel owner, string name, uint address)
        {
            this.owner = owner;
            Name = name;
            Address = address;
        }

        public string Name { get; }

        public uint Address { get; }

        public string AddressText => $"0x{Address:X4}";

        [ObservableProperty]
        private string value = string.Empty;

        [ObservableProperty]
        private string decoded = string.Empty;

        [RelayCommand]
        public async Task ReadAsync()
        {
            var reply = await owner.Gvcp.ReadRegistersAsync(Address).ConfigureAwait(true);
            if (reply.IsSuccess)
            {
                Value = $"0x{reply.RegisterValue:X8}";
                Decoded = $"{reply.RegisterValue}  {DeviceControlViewModel.FormatAscii(reply.RegisterValue)}";
            }
            else
            {
                Value = string.Empty;
                Decoded = reply.Status.ToString();
            }
        }

        [RelayCommand]
        private async Task Write()
        {
            if (!DeviceControlViewModel.TryParseNumber(Value, out uint number))
            {
                Decoded = "Not a number";
                return;
            }
            var reply = await owner.Gvcp.WriteRegistersAsync(new[] { Address }, new[] { number }).ConfigureAwait(true);
            Decoded = reply.IsSuccess ? "Written" : reply.Status.ToString();
            if (reply.IsSuccess) await ReadAsync().ConfigureAwait(true);
        }
    }
}
