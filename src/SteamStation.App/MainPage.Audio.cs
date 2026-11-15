using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SteamStation.Core.Audio;
using SteamStation.Core.Configuration;

namespace SteamStation.App;

public sealed partial class MainPage
{
    private async Task<StackPanel> CreateAudioSectionAsync()
    {
        IAudioOutputController audio = ((App)Application.Current).Services.GetRequiredService<IAudioOutputController>();
        var section = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
        IReadOnlyList<AudioDevice>? live = null;
        string? enumerationError = null;

        async Task EditAsync(Func<AudioSettings, AudioSettings> edit)
        {
            await _settingsSaveGate.WaitAsync();
            try
            {
                _settings = await _serializedStore.UpdateAsync(current => current with { Audio = edit(current.Audio) });
                SetStatus("Audio output saved automatically.");
            }
            catch (Exception exception) { SetStatus("Audio output could not be saved: " + exception.Message, false); }
            finally { _settingsSaveGate.Release(); }
            Render();
        }

        Button SmallButton(string text, bool enabled, Func<Task> click)
        {
            var button = new Button { Content = text, IsEnabled = enabled, MinWidth = 36 };
            button.Click += async (_, _) => await click();
            return button;
        }

        void Render()
        {
            section.Children.Clear();
            section.Children.Add(SectionHeader("Audio output"));
            section.Children.Add(InfoText("When Play mode starts, SteamStation switches the default audio output to the first connected device in this list and restores the previous output when you return to the desktop. With no connected device in the list, the output is left unchanged. Changes are saved automatically."));
            section.Children.Add(InfoText("HDMI/DisplayPort audio devices only exist while their screen is active. For Play mode choose the TV's audio device."));
            if (enumerationError is not null)
            {
                var failure = InfoText(string.Empty);
                SetInlineStatus(failure, "Audio devices could not be listed: " + enumerationError + " The saved list is shown as is.", false);
                section.Children.Add(failure);
            }
            IReadOnlyList<AudioDevice> priority = _settings.Audio.Priority;
            IReadOnlyList<AudioChoice> rows = AudioDeviceLists.Annotate(priority, live);
            if (rows.Count == 0) section.Children.Add(InfoText("No devices in the priority list."));
            for (int index = 0; index < rows.Count; index++)
            {
                int position = index; AudioDevice device = rows[index].Device;
                var name = new TextBlock { Text = $"{index + 1}. {rows[index].Label}", Width = 360, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                section.Children.Add(Row(name,
                    SmallButton("Up", position > 0, () => EditAsync(settings => settings with { Priority = AudioDeviceLists.Move(settings.Priority, position, -1) })),
                    SmallButton("Down", position < rows.Count - 1, () => EditAsync(settings => settings with { Priority = AudioDeviceLists.Move(settings.Priority, position, 1) })),
                    SmallButton("Remove", true, () => EditAsync(settings => settings with { Priority = AudioDeviceLists.Remove(settings.Priority, device.Id) }))));
            }

            IReadOnlyList<AudioChoice> choices = AudioDeviceLists.AddChoices(live, _settings.Audio.Known, priority);
            var picker = new ComboBox { Header = "Add a device", Width = 360, HorizontalAlignment = HorizontalAlignment.Left, PlaceholderText = choices.Count == 0 ? "No other devices available" : "Select a device", IsEnabled = choices.Count > 0 };
            foreach (AudioChoice choice in choices) picker.Items.Add(new ComboBoxItem { Content = choice.Label, Tag = choice });
            var add = new Button { Content = "Add", VerticalAlignment = VerticalAlignment.Bottom };
            add.Click += async (_, _) =>
            {
                if ((picker.SelectedItem as ComboBoxItem)?.Tag is not AudioChoice chosen) return;
                await EditAsync(settings => settings with
                {
                    Priority = AudioDeviceLists.Append(settings.Priority, chosen.Device),
                    Known = chosen.Connected == true ? AudioDeviceLists.Append(settings.Known, chosen.Device) : settings.Known,
                });
            };
            var refreshDevices = new Button { Content = "Refresh devices", VerticalAlignment = VerticalAlignment.Bottom };
            refreshDevices.Click += async (_, _) => { await LoadLiveAsync(); Render(); };
            var forget = new Button { Content = "Forget", IsEnabled = false, VerticalAlignment = VerticalAlignment.Bottom };
            ToolTipService.SetToolTip(forget, "Stop remembering the selected device that is not connected");
            picker.SelectionChanged += (_, _) => forget.IsEnabled = (picker.SelectedItem as ComboBoxItem)?.Tag is AudioChoice { Connected: false };
            forget.Click += async (_, _) =>
            {
                if ((picker.SelectedItem as ComboBoxItem)?.Tag is not AudioChoice { Connected: false } chosen) return;
                await EditAsync(settings => settings with { Known = AudioDeviceLists.Remove(settings.Known, chosen.Device.Id) });
            };
            section.Children.Add(Row(picker, add, forget, refreshDevices));
        }

        async Task LoadLiveAsync()
        {
            try { live = await audio.EnumerateAsync(CancellationToken.None); enumerationError = null; }
            catch (Exception exception) { live = null; enumerationError = exception.Message; }
        }

        await LoadLiveAsync();
        Render();
        return section;
    }
}
