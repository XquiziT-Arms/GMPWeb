// Copyright © 2026 XquiziT Arms. Licensed under the GNU General Public License v3.0; see LICENSE and NOTICE.

using Grt.App;

namespace GmpWeb;

/// <summary>GMP Web's own page texts that GMP has no string for, in GMP's languages. A text GMP's Strings.resx gets
/// under the same key wins (with its translations, and the user's edits of them).</summary>
public static class WebStrings
{
    public static readonly string[] Keys = { "Web_OpenFromDevice", "Web_SaveToDevice", "Web_Share", "Web_SharedSaved", "Web_Summary" };

    /// <summary>Language code → the texts in Keys' order.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Texts = new Dictionary<string, string[]>
    {
        ["en"] = new[] { "Open from this device…", "Save a copy to this device", "Share…", "Saved to Downloads. To send it, share it from your Files app.", "Summary" },
        ["af"] = new[] { "Maak van hierdie toestel oop…", "Stoor 'n kopie op hierdie toestel", "Deel…", "In Aflaaie gestoor. Om dit te stuur, deel dit vanuit jou Lêers-program.", "Opsomming" },
        ["cs"] = new[] { "Otevřít z tohoto zařízení…", "Uložit kopii do tohoto zařízení", "Sdílet…", "Uloženo do Stažených souborů. Chcete-li soubor odeslat, sdílejte ho z aplikace Soubory.", "Souhrn" },
        ["da"] = new[] { "Åbn fra denne enhed…", "Gem en kopi på denne enhed", "Del…", "Gemt i Downloads. Del filen fra appen Filer for at sende den.", "Oversigt" },
        ["de"] = new[] { "Von diesem Gerät öffnen…", "Kopie auf diesem Gerät speichern", "Teilen…", "In „Downloads“ gespeichert. Zum Senden teilen Sie die Datei aus Ihrer Dateien-App.", "Zusammenfassung" },
        ["el"] = new[] { "Άνοιγμα από αυτήν τη συσκευή…", "Αποθήκευση αντιγράφου σε αυτήν τη συσκευή", "Κοινή χρήση…", "Αποθηκεύτηκε στις Λήψεις. Για να το στείλετε, κοινοποιήστε το από την εφαρμογή Αρχεία.", "Περίληψη" },
        ["es"] = new[] { "Abrir desde este dispositivo…", "Guardar una copia en este dispositivo", "Compartir…", "Guardado en Descargas. Para enviarlo, compártalo desde la app Archivos.", "Resumen" },
        ["es-419"] = new[] { "Abrir desde este dispositivo…", "Guardar una copia en este dispositivo", "Compartir…", "Guardado en Descargas. Para enviarlo, compártalo desde la app Archivos.", "Resumen" },
        ["fi"] = new[] { "Avaa tältä laitteelta…", "Tallenna kopio tälle laitteelle", "Jaa…", "Tallennettu Lataukset-kansioon. Lähetä se jakamalla se Tiedostot-sovelluksesta.", "Yhteenveto" },
        ["fr"] = new[] { "Ouvrir depuis cet appareil…", "Enregistrer une copie sur cet appareil", "Partager…", "Enregistré dans Téléchargements. Pour l'envoyer, partagez-le depuis votre application Fichiers.", "Résumé" },
        ["hr"] = new[] { "Otvori s ovog uređaja…", "Spremi kopiju na ovaj uređaj", "Podijeli…", "Spremljeno u Preuzimanja. Da biste je poslali, podijelite je iz aplikacije Datoteke.", "Sažetak" },
        ["hu"] = new[] { "Megnyitás erről az eszközről…", "Másolat mentése erre az eszközre", "Megosztás…", "Mentve a Letöltések mappába. Elküldéséhez ossza meg a Fájlok alkalmazásból.", "Összegzés" },
        ["it"] = new[] { "Apri da questo dispositivo…", "Salva una copia su questo dispositivo", "Condividi…", "Salvato in Download. Per inviarlo, condividilo dall'app File.", "Riepilogo" },
        ["ja"] = new[] { "このデバイスから開く…", "このデバイスにコピーを保存", "共有…", "「ダウンロード」に保存しました。送るには、「ファイル」アプリから共有してください。", "サマリー" },
        ["ko"] = new[] { "이 기기에서 열기…", "이 기기에 사본 저장", "공유…", "다운로드에 저장했습니다. 보내려면 파일 앱에서 공유하세요.", "요약" },
        ["nb"] = new[] { "Åpne fra denne enheten…", "Lagre en kopi på denne enheten", "Del…", "Lagret i Nedlastinger. Del filen fra Filer-appen for å sende den.", "Sammendrag" },
        ["nl"] = new[] { "Openen vanaf dit apparaat…", "Een kopie op dit apparaat opslaan", "Delen…", "Opgeslagen in Downloads. Deel het vanuit je app Bestanden om het te versturen.", "Samenvatting" },
        ["pl"] = new[] { "Otwórz z tego urządzenia…", "Zapisz kopię na tym urządzeniu", "Udostępnij…", "Zapisano w Pobranych. Aby wysłać plik, udostępnij go z aplikacji Pliki.", "Podsumowanie" },
        ["pt"] = new[] { "Abrir deste dispositivo…", "Guardar uma cópia neste dispositivo", "Partilhar…", "Guardado em Transferências. Para o enviar, partilhe-o a partir da aplicação Ficheiros.", "Resumo" },
        ["pt-br"] = new[] { "Abrir deste dispositivo…", "Salvar uma cópia neste dispositivo", "Compartilhar…", "Salvo em Downloads. Para enviá-lo, compartilhe-o pelo app Arquivos.", "Resumo" },
        ["ro"] = new[] { "Deschidere de pe acest dispozitiv…", "Salvare copie pe acest dispozitiv", "Partajare…", "Salvat în Descărcări. Pentru a-l trimite, partajați-l din aplicația Fișiere.", "Rezumat" },
        ["ru"] = new[] { "Открыть с этого устройства…", "Сохранить копию на это устройство", "Поделиться…", "Сохранено в «Загрузки». Чтобы отправить файл, поделитесь им из приложения «Файлы».", "Сводка" },
        ["sk"] = new[] { "Otvoriť z tohto zariadenia…", "Uložiť kópiu do tohto zariadenia", "Zdieľať…", "Uložené do Stiahnutých súborov. Ak chcete súbor odoslať, zdieľajte ho z aplikácie Súbory.", "Súhrn" },
        ["sl"] = new[] { "Odpri iz te naprave…", "Shrani kopijo v to napravo", "Deli…", "Shranjeno v Prenose. Za pošiljanje datoteko delite iz aplikacije Datoteke.", "Povzetek" },
        ["sv"] = new[] { "Öppna från den här enheten…", "Spara en kopia på den här enheten", "Dela…", "Sparad i Hämtade filer. Skicka den genom att dela den från appen Filer.", "Sammanfattning" },
        ["uk"] = new[] { "Відкрити з цього пристрою…", "Зберегти копію на цей пристрій", "Поділитися…", "Збережено в «Завантаження». Щоб надіслати файл, поділіться ним із програми «Файли».", "Підсумок" },
        ["zh"] = new[] { "从此设备打开…", "将副本保存到此设备", "分享…", "已保存到“下载”。要发送它，请在“文件”应用中分享。", "摘要" },
    };

    /// <summary>The text in the language shown (GuiLanguages.Running), else in English.</summary>
    public static string Get(string key, string language) =>
        Strings.Find(key) is { } gmp ? Strings.WithoutAccessKey(gmp)
        : (Texts.GetValueOrDefault(language) ?? Texts["en"])[Array.IndexOf(Keys, key)];
}
