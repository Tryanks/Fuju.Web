using Fuju;
using Fuju.Fluent;
using static Fuju.UI;

namespace Showcase;

public sealed partial class TextFieldsPage : Component
{
    [State] public partial string PrimaryText { get; set; } = "";
    [State] public partial string SecondText { get; set; } = "";
    [State] public partial string PasswordText { get; set; } = "";
    [State] public partial string MultilineText { get; set; } = "";
    [State] public partial int UserEditCount { get; set; }

    protected override Node Build() =>
        Column(
            ShowcaseShell.Card(
                "Native Browser Text Inputs",
                Column(
                    Row(
                        TextField(() => PrimaryText, v =>
                        {
                            PrimaryText = v;
                            UserEditCount++;
                        }).Header("Primary Input").AccessibleName("Primary Input").Placeholder("Type here").Width(220).TestId("tf-primary"),
                        TextField(() => SecondText, v => SecondText = v)
                            .Header("Second Input").AccessibleName("Second Input").Placeholder("Tab target").Width(180).TestId("tf-second"),
                        PasswordBox(() => PasswordText, v => PasswordText = v)
                            .Header("Password").AccessibleName("Password").Placeholder("Enter secret").Width(200).TestId("tf-password"),
                        TextArea(() => MultilineText, v => MultilineText = v)
                            .Header("Multiline").AccessibleName("Multiline").Placeholder("Multiline notes").Width(250).Height(92).TestId("tf-multiline")
                    ).Gap(16).AlignItems(Align.Start),
                    Row(
                        Button("Set Programmatic", () => PrimaryText = "Programmatic 42").TestId("tf-set-btn"),
                        Button("Clear Text", () => PrimaryText = "").TestId("tf-clear-btn"),
                        Text(() => $"Mirror=[{PrimaryText}]; Edits={UserEditCount}; Second=[{SecondText}]; Multi=[{MultilineText.Replace("\n", "\\n")}]")
                            .TextStyle(FluentTextStyles.Body)
                            .TestId("tf-mirror")
                    ).Gap(12).AlignItems(Align.Center)
                ).Gap(14),
                "textfields-card")
        ).AlignItems(Align.Stretch);
}
