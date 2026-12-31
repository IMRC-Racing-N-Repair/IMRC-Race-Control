using System.Globalization;
using System.Text.Json;
using IMRCRaceControl.Localization;
using IMRCRaceControl.Models;

internal static class LocalizationChecks
{
    public static int Run()
    {
        var checks=0;
        void Check(bool value,string detail) { if(!value) throw new Exception("Localization: "+detail); checks++; }
        var original=UiLanguage.CurrentCode;
        var culture=CultureInfo.CurrentCulture;
        try
        {
            Check(UiLanguage.Options.Count==8,"all eight language choices");
            Check(UiLanguage.PhraseCount>=500,"embedded translation catalog");
            Check(JsonSerializer.Deserialize<AppSettings>("{}")!.UiLanguageCode=="en","legacy settings default to English");
            foreach(var lang in UiLanguage.Options)
            {
                UiLanguage.SetLanguage(lang.Code);
                var settings=new AppSettings{UiLanguageCode=lang.Code};
                var reloaded=JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
                Check(reloaded.UiLanguageCode==lang.Code,"saved language "+lang.Code);
                foreach(var caption in new[]{"Settings","Language","Driver","Race","Track Records","Save","From date","Through date","Selected classes","Search classes","Add selected classes"})
                    Check(!string.IsNullOrWhiteSpace(UiLanguage.T(caption)) && (lang.Code=="en" || UiLanguage.T(caption)!=caption),lang.Code+" "+caption);
                Check(UiLanguage.T("Jane Doe #137")=="Jane Doe #137","untranslated user data");
                Check(UiLanguage.T("4:00.882")=="4:00.882","race times unchanged");
                Check(CultureInfo.CurrentCulture==culture,"numeric/date culture unchanged");
                Check(DashboardColumnCatalog.ColumnId("GAP AHEAD")=="GAP BEHIND","dashboard ID unchanged");
            }
            UiLanguage.SetLanguage("cs");
            Check(UiLanguage.T("Settings")=="Nastavení"&&UiLanguage.T("TRACK RECORDS")=="REKORDY TRATI","Czech translations");
            Check(UiLanguage.T("  Driver  ")=="  Jezdec  ","case and spacing");
            UiLanguage.SetLanguage("unsupported");
            Check(UiLanguage.CurrentCode=="en" && UiLanguage.T("Driver")=="Driver","unknown language falls back to English");
            var invalid=new AppSettings{UiLanguageCode="xx"};
            Check(invalid.UiLanguageCode=="en","invalid persisted code normalized");
            Console.WriteLine($"PASS: {checks} locale, translation catalog, stable ID and settings persistence checks.");
            return checks;
        }
        finally { UiLanguage.SetLanguage(original); }
    }
}
