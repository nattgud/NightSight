using NightSight.Core.Platform;

namespace NightSight.Core.Checks;

/// <summary>BIOS-instruktioner anpassade efter moderkortets tillverkare.</summary>
public static class BiosGuide
{
    public static string EnterBios(BoardVendor v) => v switch
    {
        BoardVendor.Asus => L.T("Starta om datorn och tryck upprepade gånger på Delete (eller F2) när ASUS-loggan syns.", "Restart the PC and repeatedly press Delete (or F2) when the ASUS logo appears."),
        BoardVendor.Msi => L.T("Starta om datorn och tryck upprepade gånger på Delete när MSI-loggan syns.", "Restart the PC and repeatedly press Delete when the MSI logo appears."),
        BoardVendor.Gigabyte => L.T("Starta om datorn och tryck upprepade gånger på Delete när GIGABYTE/AORUS-loggan syns.", "Restart the PC and repeatedly press Delete when the GIGABYTE/AORUS logo appears."),
        BoardVendor.AsRock => L.T("Starta om datorn och tryck upprepade gånger på F2 eller Delete när ASRock-loggan syns.", "Restart the PC and repeatedly press F2 or Delete when the ASRock logo appears."),
        BoardVendor.Dell => L.T("Starta om datorn och tryck upprepade gånger på F2 när Dell-loggan syns.", "Restart the PC and repeatedly press F2 when the Dell logo appears."),
        BoardVendor.Hp => L.T("Starta om datorn och tryck upprepade gånger på F10 (ibland Esc, sedan F10).", "Restart the PC and repeatedly press F10 (sometimes Esc, then F10)."),
        BoardVendor.Lenovo => L.T("Starta om datorn och tryck upprepade gånger på F1 eller F2 (på vissa modeller Enter, sedan F1).", "Restart the PC and repeatedly press F1 or F2 (on some models Enter, then F1)."),
        BoardVendor.Acer => L.T("Starta om datorn och tryck upprepade gånger på Delete eller F2.", "Restart the PC and repeatedly press Delete or F2."),
        _ => L.T("Starta om datorn och tryck upprepade gånger på Delete eller F2 när tillverkarens logga syns. ", "Restart the PC and repeatedly press Delete or F2 when the manufacturer's logo appears. ") +
             L.T("Du kan också gå via Inställningar → System → Återställning → Avancerad start → Starta om nu → Felsök → Avancerade alternativ → Inställningar för UEFI-inbyggd programvara.", "You can also go via Settings → System → Recovery → Advanced startup → Restart now → Troubleshoot → Advanced options → UEFI Firmware Settings."),
    };

    public static IReadOnlyList<string> XmpSteps(BoardVendor v)
    {
        var steps = new List<string> { EnterBios(v) };
        steps.AddRange(v switch
        {
            BoardVendor.Asus => new[]
            {
                L.T("Tryck F7 för att gå till \"Advanced Mode\" om du är i \"EZ Mode\".", "Press F7 to go to \"Advanced Mode\" if you are in \"EZ Mode\"."),
                L.T("Gå till fliken \"Ai Tweaker\" (Intel) eller \"Extreme Tweaker\" (AMD).", "Go to the \"Ai Tweaker\" (Intel) or \"Extreme Tweaker\" (AMD) tab."),
                L.T("Ställ \"Ai Overclock Tuner\" på \"XMP I\" (Intel) eller \"EXPO I\" / \"D.O.C.P.\" (AMD).", "Set \"Ai Overclock Tuner\" to \"XMP I\" (Intel) or \"EXPO I\" / \"D.O.C.P.\" (AMD)."),
            },
            BoardVendor.Msi => new[]
            {
                L.T("I \"EZ Mode\" klickar du på knappen \"XMP\" / \"A-XMP\" / \"EXPO\" uppe till vänster så att den lyser.", "In \"EZ Mode\", click the \"XMP\" / \"A-XMP\" / \"EXPO\" button in the top left so it lights up."),
                L.T("Välj \"Profile 1\".", "Choose \"Profile 1\"."),
            },
            BoardVendor.Gigabyte => new[]
            {
                L.T("Tryck F2 för att växla till \"Advanced Mode\" om det behövs.", "Press F2 to switch to \"Advanced Mode\" if needed."),
                L.T("Gå till fliken \"Tweaker\".", "Go to the \"Tweaker\" tab."),
                L.T("Ställ \"Extreme Memory Profile (X.M.P.)\" eller \"EXPO\" på \"Profile1\".", "Set \"Extreme Memory Profile (X.M.P.)\" or \"EXPO\" to \"Profile1\"."),
            },
            BoardVendor.AsRock => new[]
            {
                L.T("Gå till fliken \"OC Tweaker\" och sedan \"DRAM Configuration\".", "Go to the \"OC Tweaker\" tab and then \"DRAM Configuration\"."),
                L.T("Ställ \"Load XMP Setting\" / \"Load EXPO Setting\" på \"XMP 2.0 Profile 1\" eller \"EXPO Profile 1\".", "Set \"Load XMP Setting\" / \"Load EXPO Setting\" to \"XMP 2.0 Profile 1\" or \"EXPO Profile 1\"."),
            },
            BoardVendor.Dell or BoardVendor.Hp or BoardVendor.Lenovo or BoardVendor.Acer => new[]
            {
                L.T("Färdigbyggda datorer saknar ofta inställningen. Leta efter \"XMP\", \"Memory Profile\" eller \"Performance\" under minnesinställningarna.", "Prebuilt PCs often lack the setting. Look for \"XMP\", \"Memory Profile\" or \"Performance\" under the memory settings."),
                L.T("Finns den inte går det inte att ändra – det är inget fel på datorn.", "If it is not there, it cannot be changed – that is not a fault with the PC."),
            },
            _ => new[]
            {
                L.T("Leta efter en inställning som heter \"XMP\", \"EXPO\", \"D.O.C.P.\" eller \"Memory Profile\" (ofta under en flik för överklockning).", "Look for a setting called \"XMP\", \"EXPO\", \"D.O.C.P.\" or \"Memory Profile\" (often under an overclocking tab)."),
                L.T("Välj \"Profile 1\".", "Choose \"Profile 1\"."),
            },
        });
        steps.Add(L.T("Spara och starta om med F10 (\"Save & Exit\").", "Save and restart with F10 (\"Save & Exit\")."));
        steps.Add(L.T("Om datorn inte startar efter tre försök återställer de flesta moderkort inställningen automatiskt. Kör sedan NightSight igen och kontrollera.", "If the PC does not start after three attempts, most motherboards reset the setting automatically. Then run NightSight again and check."));
        return steps;
    }

    public static IReadOnlyList<string> ResizableBarSteps(BoardVendor v)
    {
        var steps = new List<string>
        {
            L.T("Uppdatera grafikdrivrutinen först (Resizable BAR kräver en ny drivrutin och ibland ny BIOS).", "Update the graphics driver first (Resizable BAR needs a new driver and sometimes a new BIOS)."),
            EnterBios(v),
        };
        steps.AddRange(v switch
        {
            BoardVendor.Asus => new[] { L.T("Gå till Advanced → PCI Subsystem Settings.", "Go to Advanced → PCI Subsystem Settings."), L.T("Slå på \"Above 4G Decoding\" och \"Re-Size BAR Support\".", "Turn on \"Above 4G Decoding\" and \"Re-Size BAR Support\".") },
            BoardVendor.Msi => new[] { L.T("Gå till Settings → Advanced → PCIe/PCI Sub-system Settings.", "Go to Settings → Advanced → PCIe/PCI Sub-system Settings."), L.T("Slå på \"Above 4G memory/Crypto Currency mining\" och \"Re-Size BAR Support\".", "Turn on \"Above 4G memory/Crypto Currency mining\" and \"Re-Size BAR Support\".") },
            BoardVendor.Gigabyte => new[] { L.T("Gå till Settings → IO Ports.", "Go to Settings → IO Ports."), L.T("Slå på \"Above 4G Decoding\" och \"Re-Size BAR Support\".", "Turn on \"Above 4G Decoding\" and \"Re-Size BAR Support\".") },
            BoardVendor.AsRock => new[] { L.T("Gå till Advanced → Chipset Configuration.", "Go to Advanced → Chipset Configuration."), L.T("Slå på \"Above 4G Decoding\" och \"C.A.M. (Clever Access Memory)\".", "Turn on \"Above 4G Decoding\" and \"C.A.M. (Clever Access Memory)\".") },
            _ => new[] { L.T("Leta efter \"Above 4G Decoding\" och \"Resizable BAR\" / \"Re-Size BAR\" / \"Smart Access Memory\" och slå på båda.", "Look for \"Above 4G Decoding\" and \"Resizable BAR\" / \"Re-Size BAR\" / \"Smart Access Memory\" and turn both on.") },
        });
        steps.Add(L.T("CSM (\"Compatibility Support Module\") måste vara avstängt. Ändra INTE det om Windows installerades i äldre läge (MBR), då startar datorn inte.", "CSM (\"Compatibility Support Module\") must be turned off. Do NOT change it if Windows was installed in legacy mode (MBR), then the PC will not start."));
        steps.Add(L.T("Spara och starta om med F10.", "Save and restart with F10."));
        return steps;
    }
}
