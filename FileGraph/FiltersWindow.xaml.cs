using System.Windows;
using System.Windows.Controls;

namespace FileGraph
{
    public partial class FiltersWindow : Window
    {
        private readonly string AllFilesExtension;
        private readonly Dictionary<string, string> ExtensionToLabel;
        private readonly Dictionary<string, CheckBox> TypeCheckBoxes = new();
        public HashSet<string> SelectedExtensions { get; private set; } = new();
        private bool _updatingAllFiles;

        public FiltersWindow(
            string allFilesExtension,
            Dictionary<string, string> extensionToLabel,
            HashSet<string> initiallySelected)
        {
            InitializeComponent();

            AllFilesExtension = allFilesExtension;
            ExtensionToLabel = extensionToLabel;
            BuildFileTypeList(initiallySelected);
        }

        private void BuildFileTypeList(HashSet<string> initiallySelected)
        {
            bool allFilesSelected = initiallySelected.Contains(AllFilesExtension);

            IOrderedEnumerable<IGrouping<string, KeyValuePair<string, string>>> groups = ExtensionToLabel
                .GroupBy(x => x.Value)
                .OrderBy(g => g.Key);

            foreach (IGrouping<string, KeyValuePair<string, string>> group in groups)
            {
                List<string> extensions = group
                    .Select(x => x.Key)
                    .ToList();

                CheckBox checkBox = new CheckBox
                {
                    Content = group.Key,
                    Margin = new Thickness(0, 4, 0, 4),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    IsChecked = allFilesSelected || extensions.Any(ext => initiallySelected.Contains(ext))
                };

                checkBox.Checked += (_, _) => UpdateAllFilesCheckBox();
                checkBox.Unchecked += (_, _) => UpdateAllFilesCheckBox();

                FileTypesPanel.Children.Add(checkBox);

                foreach (string extension in extensions)
                {
                    TypeCheckBoxes[extension] = checkBox;
                }
            }

            UpdateAllFilesCheckBox();
        }

        private void AllFilesCheckBox_Checked(object sender, RoutedEventArgs e)
        {
            SetAllFileTypes(true);
        }

        private void AllFilesCheckBox_Unchecked(object sender, RoutedEventArgs e)
        {
            SetAllFileTypes(false);
        }

        private void SetAllFileTypes(bool isChecked)
        {
            if (_updatingAllFiles)
                return;

            foreach (CheckBox checkBox in TypeCheckBoxes.Values.Distinct())
                checkBox.IsChecked = isChecked;
        }

        private void UpdateAllFilesCheckBox()
        {
            bool allChecked = TypeCheckBoxes.Values
                .Distinct()
                .All(cb => cb.IsChecked == true);

            _updatingAllFiles = true;
            AllFilesCheckBox.IsChecked = allChecked;
            _updatingAllFiles = false;
        }

        private void ApplyFilters_Click(object sender, RoutedEventArgs e)
        {
            if (AllFilesCheckBox.IsChecked == true)
            {
                SelectedExtensions = new HashSet<string>
                {
                    AllFilesExtension
                };
            }
            else
            {
                SelectedExtensions = TypeCheckBoxes
                    .Where(pair => pair.Value.IsChecked == true)
                    .Select(pair => pair.Key)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            DialogResult = true;
        }
    }
}
