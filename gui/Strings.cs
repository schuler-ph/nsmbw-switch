using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace NsmbwBuilder;

/// <summary>
/// The GUI's texts in ten languages. Docker's and the build's own output (the log) stay English.
/// A key missing in a language falls back to English. Translations improve by pull request.
/// </summary>
public static partial class L
{
    public sealed record Language(string Code, string Name);

    /// <summary>The languages, by their own names, in the order of the picker.</summary>
    public static readonly Language[] Languages =
    [
        new("en", "English"),
        new("de", "Deutsch"),
        new("es", "Español"),
        new("fr", "Français"),
        new("it", "Italiano"),
        new("pt-BR", "Português (Brasil)"),
        new("ru", "Русский"),
        new("ja", "日本語"),
        new("ko", "한국어"),
        new("zh", "简体中文"),
    ];

    public static string Current { get; private set; } = "en";

    public static event Action? Changed;

    /// <summary>The user picked a language: use it and remember it.</summary>
    public static void Set(string code)
    {
        Use(code);
        Save();
    }

    /// <summary>Use a language for this run only (--lang), without changing the saved choice.</summary>
    public static void Use(string code)
    {
        Current = Languages.Any(l => l.Code == code) ? code : "en";
        Changed?.Invoke();
    }

    public static string T(string key, params object[] args)
    {
        var text = Wizard.TryGetValue(Current, out var w) && w.TryGetValue(key, out var wt) ? wt
            : Texts.TryGetValue(Current, out var lang) && lang.TryGetValue(key, out var t) ? t
            : Wizard["en"].TryGetValue(key, out var wen) ? wen
            : Texts["en"].TryGetValue(key, out var en) ? en : key;
        return args.Length == 0 ? text : string.Format(text, args);
    }

    /// <summary>The saved choice, else the system's language, else English.</summary>
    public static void Init()
    {
        var saved = Load();
        Current = saved ?? Match(SystemLanguage()) ?? "en";
    }

    private static string? Match(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        tag = tag.Replace('_', '-').Split('.', '@')[0].ToLowerInvariant();
        if (tag.StartsWith("pt")) return "pt-BR";
        if (tag.StartsWith("zh")) return "zh";
        var two = tag.Split('-')[0];
        return Languages.FirstOrDefault(l => l.Code == two)?.Code;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetUserDefaultLocaleName(StringBuilder name, int size);

    private static string? SystemLanguage()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var sb = new StringBuilder(85);
                return GetUserDefaultLocaleName(sb, sb.Capacity) > 0 ? sb.ToString() : null;
            }
            foreach (var v in new[] { "LC_ALL", "LC_MESSAGES", "LANG" })
            {
                var value = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(value) && value != "C" && value != "POSIX") return value;
            }
            if (OperatingSystem.IsMacOS())
            {
                var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("defaults", "read -g AppleLocale")
                    { RedirectStandardOutput = true, UseShellExecute = false });
                var output = p?.StandardOutput.ReadToEnd().Trim();
                p?.WaitForExit(3000);
                return output;
            }
        }
        catch (Exception)
        {
        }
        return null;
    }

    private static string SettingsFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NsmbwSwitchBuilder", "settings.json");

    private static string? Load()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(SettingsFile));
            var code = doc.RootElement.GetProperty("language").GetString();
            return Languages.Any(l => l.Code == code) ? code : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Dictionary<string, string> { ["language"] = Current }));
        }
        catch (Exception)
        {
        }
    }

    // ------------------------------------------------------------------ texts

    private static readonly Dictionary<string, Dictionary<string, string>> Texts = new()
    {
        ["en"] = new()
        {
            ["intro"] = "Builds New Super Mario Bros. Wii (and Newer) for a modded Nintendo Switch from your own disc. Nothing of the game leaves this computer.",
            ["language"] = "Language",
            ["docker_looking"] = "Looking for Docker…",
            ["docker_found"] = "✔ Docker {0}",
            ["docker_found_wsl"] = "✔ Docker {0} in WSL",
            ["docker_arm"] = " (Apple Silicon: the build runs emulated and takes longer)",
            ["docker_missing"] = "Docker not found or not running.",
            ["hint_windows"] = "Install Docker Desktop (docker.com) and start it, or Docker Engine in WSL2.",
            ["hint_mac"] = "Install Docker Desktop (docker.com) and start it.",
            ["hint_linux"] = "Install Docker Engine (docs.docker.com/engine/install) and allow your user to use it (group docker).",
            ["check_again"] = "Check again",
            ["disc_label"] = "Disc image",
            ["disc_drop"] = "Drop New Super Mario Bros. Wii (USA, Rev 1) here: .iso, .wbfs, .rvz, .wia or an extracted folder",
            ["file_btn"] = "File…",
            ["folder_btn"] = "Folder…",
            ["newer_label"] = "Newer (optional)",
            ["newer_drop"] = "Drop Newer_W_1.30.zip from newerteam.com to also build Newer Super Mario Bros. Wii",
            ["icons_label"] = "Icons (optional)",
            ["icon_nsmbw"] = "nsmbw.nro icon…",
            ["icon_newer"] = "newer.nro icon…",
            ["icon_hint"] = "256×256 JPEG",
            ["out_label"] = "Output folder",
            ["advanced"] = "Advanced",
            ["image_label"] = "Build image",
            ["build"] = "Build",
            ["cancel"] = "Cancel",
            ["open_out"] = "Open output folder",
            ["pick_game_folder"] = "Extracted game (files/ and sys/)",
            ["not_disc"] = "Not a disc image: {0}",
            ["not_zip"] = "Not Newer's zip: {0}",
            ["choose_out"] = "Choose an output folder.",
            ["preparing"] = "Preparing…",
            ["downloading"] = "Downloading the build image (once, several GB)…",
            ["download_failed"] = "Could not download the build image; see the log.",
            ["building"] = "Building {0} into {1}",
            ["done"] = "Done in {0} min. Copy the folder switch from the output folder to the root of your SD card.",
            ["failed"] = "The build failed (exit code {0}); see the log.",
            ["cancelled"] = "Cancelled.",
            ["cancelling"] = "Cancelling…",
            ["error"] = "Error: {0}",
            ["step_start"] = "Step {0} of {1}: {2}…",
            ["step_done"] = "Step {0} of {1}: {2} done ({3} s)",
            ["step_failed"] = "Step {0} of {1}: {2} failed",
            ["open_failed"] = "Could not open the folder: {0}",
            ["s_check game"] = "checking the game",
            ["s_unpack game"] = "unpacking the game",
            ["s_newer game"] = "preparing Newer",
            ["s_switch deps"] = "graphics libraries",
            ["s_translate"] = "translating the code",
            ["s_switch build"] = "building",
            ["s_copy to output"] = "copying to the output folder",
        },
        ["de"] = new()
        {
            ["intro"] = "Baut New Super Mario Bros. Wii (und Newer) für eine modifizierte Nintendo Switch aus deiner eigenen Disc. Nichts vom Spiel verlässt diesen Computer.",
            ["language"] = "Sprache",
            ["docker_looking"] = "Suche Docker…",
            ["docker_found"] = "✔ Docker {0}",
            ["docker_found_wsl"] = "✔ Docker {0} in WSL",
            ["docker_arm"] = " (Apple Silicon: Der Build läuft emuliert und dauert länger)",
            ["docker_missing"] = "Docker nicht gefunden oder nicht gestartet.",
            ["hint_windows"] = "Installiere Docker Desktop (docker.com) und starte es, oder Docker Engine in WSL2.",
            ["hint_mac"] = "Installiere Docker Desktop (docker.com) und starte es.",
            ["hint_linux"] = "Installiere Docker Engine (docs.docker.com/engine/install) und erlaube deinem Benutzer den Zugriff (Gruppe docker).",
            ["check_again"] = "Erneut prüfen",
            ["disc_label"] = "Disc-Abbild",
            ["disc_drop"] = "New Super Mario Bros. Wii (USA, Rev. 1) hierher ziehen: .iso, .wbfs, .rvz, .wia oder ein entpackter Ordner",
            ["file_btn"] = "Datei…",
            ["folder_btn"] = "Ordner…",
            ["newer_label"] = "Newer (optional)",
            ["newer_drop"] = "Newer_W_1.30.zip von newerteam.com hierher ziehen, um auch Newer Super Mario Bros. Wii zu bauen",
            ["icons_label"] = "Symbole (optional)",
            ["icon_nsmbw"] = "Symbol für nsmbw.nro…",
            ["icon_newer"] = "Symbol für newer.nro…",
            ["icon_hint"] = "JPEG, 256×256",
            ["out_label"] = "Ausgabeordner",
            ["advanced"] = "Erweitert",
            ["image_label"] = "Build-Image",
            ["build"] = "Bauen",
            ["cancel"] = "Abbrechen",
            ["open_out"] = "Ausgabeordner öffnen",
            ["pick_game_folder"] = "Entpacktes Spiel (files/ und sys/)",
            ["not_disc"] = "Kein Disc-Abbild: {0}",
            ["not_zip"] = "Nicht das Newer-ZIP: {0}",
            ["choose_out"] = "Wähle einen Ausgabeordner.",
            ["preparing"] = "Vorbereitung…",
            ["downloading"] = "Lade das Build-Image herunter (einmalig, mehrere GB)…",
            ["download_failed"] = "Das Build-Image konnte nicht geladen werden; siehe Log.",
            ["building"] = "Baue {0} nach {1}",
            ["done"] = "Fertig in {0} Min. Kopiere den Ordner switch aus dem Ausgabeordner ins Hauptverzeichnis deiner SD-Karte.",
            ["failed"] = "Der Build ist fehlgeschlagen (Exit-Code {0}); siehe Log.",
            ["cancelled"] = "Abgebrochen.",
            ["cancelling"] = "Breche ab…",
            ["error"] = "Fehler: {0}",
            ["step_start"] = "Schritt {0} von {1}: {2}…",
            ["step_done"] = "Schritt {0} von {1}: {2} fertig ({3} s)",
            ["step_failed"] = "Schritt {0} von {1}: {2} fehlgeschlagen",
            ["open_failed"] = "Ordner konnte nicht geöffnet werden: {0}",
            ["s_check game"] = "Spiel prüfen",
            ["s_unpack game"] = "Spiel entpacken",
            ["s_newer game"] = "Newer vorbereiten",
            ["s_switch deps"] = "Grafikbibliotheken",
            ["s_translate"] = "Code übersetzen",
            ["s_switch build"] = "bauen",
            ["s_copy to output"] = "in den Ausgabeordner kopieren",
        },
        ["es"] = new()
        {
            ["intro"] = "Compila New Super Mario Bros. Wii (y Newer) para una Nintendo Switch modificada a partir de tu propio disco. Nada del juego sale de este ordenador.",
            ["language"] = "Idioma",
            ["docker_looking"] = "Buscando Docker…",
            ["docker_found"] = "✔ Docker {0}",
            ["docker_found_wsl"] = "✔ Docker {0} en WSL",
            ["docker_arm"] = " (Apple Silicon: la compilación se emula y tarda más)",
            ["docker_missing"] = "Docker no se encontró o no está en ejecución.",
            ["hint_windows"] = "Instala Docker Desktop (docker.com) e inícialo, o Docker Engine en WSL2.",
            ["hint_mac"] = "Instala Docker Desktop (docker.com) e inícialo.",
            ["hint_linux"] = "Instala Docker Engine (docs.docker.com/engine/install) y permite que tu usuario lo use (grupo docker).",
            ["check_again"] = "Comprobar de nuevo",
            ["disc_label"] = "Imagen de disco",
            ["disc_drop"] = "Arrastra aquí New Super Mario Bros. Wii (EE. UU., Rev 1): .iso, .wbfs, .rvz, .wia o una carpeta extraída",
            ["file_btn"] = "Archivo…",
            ["folder_btn"] = "Carpeta…",
            ["newer_label"] = "Newer (opcional)",
            ["newer_drop"] = "Arrastra aquí Newer_W_1.30.zip de newerteam.com para compilar también Newer Super Mario Bros. Wii",
            ["icons_label"] = "Iconos (opcional)",
            ["icon_nsmbw"] = "Icono de nsmbw.nro…",
            ["icon_newer"] = "Icono de newer.nro…",
            ["icon_hint"] = "JPEG de 256×256",
            ["out_label"] = "Carpeta de salida",
            ["advanced"] = "Avanzado",
            ["image_label"] = "Imagen de compilación",
            ["build"] = "Compilar",
            ["cancel"] = "Cancelar",
            ["open_out"] = "Abrir carpeta de salida",
            ["pick_game_folder"] = "Juego extraído (files/ y sys/)",
            ["not_disc"] = "No es una imagen de disco: {0}",
            ["not_zip"] = "No es el zip de Newer: {0}",
            ["choose_out"] = "Elige una carpeta de salida.",
            ["preparing"] = "Preparando…",
            ["downloading"] = "Descargando la imagen de compilación (una vez, varios GB)…",
            ["download_failed"] = "No se pudo descargar la imagen de compilación; consulta el registro.",
            ["building"] = "Compilando {0} en {1}",
            ["done"] = "Listo en {0} min. Copia la carpeta switch de la carpeta de salida a la raíz de tu tarjeta SD.",
            ["failed"] = "La compilación falló (código de salida {0}); consulta el registro.",
            ["cancelled"] = "Cancelado.",
            ["cancelling"] = "Cancelando…",
            ["error"] = "Error: {0}",
            ["step_start"] = "Paso {0} de {1}: {2}…",
            ["step_done"] = "Paso {0} de {1}: {2} listo ({3} s)",
            ["step_failed"] = "Paso {0} de {1}: {2} falló",
            ["open_failed"] = "No se pudo abrir la carpeta: {0}",
            ["s_check game"] = "comprobando el juego",
            ["s_unpack game"] = "extrayendo el juego",
            ["s_newer game"] = "preparando Newer",
            ["s_switch deps"] = "bibliotecas gráficas",
            ["s_translate"] = "traduciendo el código",
            ["s_switch build"] = "compilando",
            ["s_copy to output"] = "copiando a la carpeta de salida",
        },
        ["fr"] = new()
        {
            ["intro"] = "Compile New Super Mario Bros. Wii (et Newer) pour une Nintendo Switch modifiée à partir de ton propre disque. Rien du jeu ne quitte cet ordinateur.",
            ["language"] = "Langue",
            ["docker_looking"] = "Recherche de Docker…",
            ["docker_found"] = "✔ Docker {0}",
            ["docker_found_wsl"] = "✔ Docker {0} dans WSL",
            ["docker_arm"] = " (Apple Silicon : la compilation est émulée et prend plus de temps)",
            ["docker_missing"] = "Docker introuvable ou non démarré.",
            ["hint_windows"] = "Installe Docker Desktop (docker.com) et lance-le, ou Docker Engine dans WSL2.",
            ["hint_mac"] = "Installe Docker Desktop (docker.com) et lance-le.",
            ["hint_linux"] = "Installe Docker Engine (docs.docker.com/engine/install) et autorise ton utilisateur (groupe docker).",
            ["check_again"] = "Vérifier à nouveau",
            ["disc_label"] = "Image disque",
            ["disc_drop"] = "Dépose ici New Super Mario Bros. Wii (USA, Rev 1) : .iso, .wbfs, .rvz, .wia ou un dossier extrait",
            ["file_btn"] = "Fichier…",
            ["folder_btn"] = "Dossier…",
            ["newer_label"] = "Newer (facultatif)",
            ["newer_drop"] = "Dépose ici Newer_W_1.30.zip de newerteam.com pour compiler aussi Newer Super Mario Bros. Wii",
            ["icons_label"] = "Icônes (facultatif)",
            ["icon_nsmbw"] = "Icône de nsmbw.nro…",
            ["icon_newer"] = "Icône de newer.nro…",
            ["icon_hint"] = "JPEG 256×256",
            ["out_label"] = "Dossier de sortie",
            ["advanced"] = "Avancé",
            ["image_label"] = "Image de compilation",
            ["build"] = "Compiler",
            ["cancel"] = "Annuler",
            ["open_out"] = "Ouvrir le dossier de sortie",
            ["pick_game_folder"] = "Jeu extrait (files/ et sys/)",
            ["not_disc"] = "Ce n'est pas une image disque : {0}",
            ["not_zip"] = "Ce n'est pas le zip de Newer : {0}",
            ["choose_out"] = "Choisis un dossier de sortie.",
            ["preparing"] = "Préparation…",
            ["downloading"] = "Téléchargement de l'image de compilation (une seule fois, plusieurs Go)…",
            ["download_failed"] = "Impossible de télécharger l'image de compilation ; voir le journal.",
            ["building"] = "Compilation de {0} dans {1}",
            ["done"] = "Terminé en {0} min. Copie le dossier switch du dossier de sortie à la racine de ta carte SD.",
            ["failed"] = "La compilation a échoué (code de sortie {0}) ; voir le journal.",
            ["cancelled"] = "Annulé.",
            ["cancelling"] = "Annulation…",
            ["error"] = "Erreur : {0}",
            ["step_start"] = "Étape {0} sur {1} : {2}…",
            ["step_done"] = "Étape {0} sur {1} : {2} terminé ({3} s)",
            ["step_failed"] = "Étape {0} sur {1} : {2} a échoué",
            ["open_failed"] = "Impossible d'ouvrir le dossier : {0}",
            ["s_check game"] = "vérification du jeu",
            ["s_unpack game"] = "extraction du jeu",
            ["s_newer game"] = "préparation de Newer",
            ["s_switch deps"] = "bibliothèques graphiques",
            ["s_translate"] = "traduction du code",
            ["s_switch build"] = "compilation",
            ["s_copy to output"] = "copie vers le dossier de sortie",
        },
        ["it"] = new()
        {
            ["intro"] = "Compila New Super Mario Bros. Wii (e Newer) per una Nintendo Switch modificata dal tuo disco. Nulla del gioco lascia questo computer.",
            ["language"] = "Lingua",
            ["docker_looking"] = "Ricerca di Docker…",
            ["docker_found"] = "✔ Docker {0}",
            ["docker_found_wsl"] = "✔ Docker {0} in WSL",
            ["docker_arm"] = " (Apple Silicon: la compilazione è emulata e richiede più tempo)",
            ["docker_missing"] = "Docker non trovato o non avviato.",
            ["hint_windows"] = "Installa Docker Desktop (docker.com) e avvialo, oppure Docker Engine in WSL2.",
            ["hint_mac"] = "Installa Docker Desktop (docker.com) e avvialo.",
            ["hint_linux"] = "Installa Docker Engine (docs.docker.com/engine/install) e consenti al tuo utente di usarlo (gruppo docker).",
            ["check_again"] = "Controlla di nuovo",
            ["disc_label"] = "Immagine disco",
            ["disc_drop"] = "Trascina qui New Super Mario Bros. Wii (USA, Rev 1): .iso, .wbfs, .rvz, .wia o una cartella estratta",
            ["file_btn"] = "File…",
            ["folder_btn"] = "Cartella…",
            ["newer_label"] = "Newer (facoltativo)",
            ["newer_drop"] = "Trascina qui Newer_W_1.30.zip da newerteam.com per compilare anche Newer Super Mario Bros. Wii",
            ["icons_label"] = "Icone (facoltativo)",
            ["icon_nsmbw"] = "Icona di nsmbw.nro…",
            ["icon_newer"] = "Icona di newer.nro…",
            ["icon_hint"] = "JPEG 256×256",
            ["out_label"] = "Cartella di destinazione",
            ["advanced"] = "Avanzate",
            ["image_label"] = "Immagine di compilazione",
            ["build"] = "Compila",
            ["cancel"] = "Annulla",
            ["open_out"] = "Apri cartella di destinazione",
            ["pick_game_folder"] = "Gioco estratto (files/ e sys/)",
            ["not_disc"] = "Non è un'immagine disco: {0}",
            ["not_zip"] = "Non è lo zip di Newer: {0}",
            ["choose_out"] = "Scegli una cartella di destinazione.",
            ["preparing"] = "Preparazione…",
            ["downloading"] = "Download dell'immagine di compilazione (una volta, diversi GB)…",
            ["download_failed"] = "Impossibile scaricare l'immagine di compilazione; vedi il log.",
            ["building"] = "Compilazione di {0} in {1}",
            ["done"] = "Fatto in {0} min. Copia la cartella switch dalla cartella di destinazione nella radice della scheda SD.",
            ["failed"] = "La compilazione non è riuscita (codice di uscita {0}); vedi il log.",
            ["cancelled"] = "Annullato.",
            ["cancelling"] = "Annullamento…",
            ["error"] = "Errore: {0}",
            ["step_start"] = "Passo {0} di {1}: {2}…",
            ["step_done"] = "Passo {0} di {1}: {2} completato ({3} s)",
            ["step_failed"] = "Passo {0} di {1}: {2} non riuscito",
            ["open_failed"] = "Impossibile aprire la cartella: {0}",
            ["s_check game"] = "controllo del gioco",
            ["s_unpack game"] = "estrazione del gioco",
            ["s_newer game"] = "preparazione di Newer",
            ["s_switch deps"] = "librerie grafiche",
            ["s_translate"] = "traduzione del codice",
            ["s_switch build"] = "compilazione",
            ["s_copy to output"] = "copia nella cartella di destinazione",
        },
        ["pt-BR"] = new()
        {
            ["intro"] = "Compila New Super Mario Bros. Wii (e Newer) para um Nintendo Switch modificado a partir do seu próprio disco. Nada do jogo sai deste computador.",
            ["language"] = "Idioma",
            ["docker_looking"] = "Procurando o Docker…",
            ["docker_found"] = "✔ Docker {0}",
            ["docker_found_wsl"] = "✔ Docker {0} no WSL",
            ["docker_arm"] = " (Apple Silicon: a compilação é emulada e demora mais)",
            ["docker_missing"] = "Docker não encontrado ou não iniciado.",
            ["hint_windows"] = "Instale o Docker Desktop (docker.com) e inicie-o, ou o Docker Engine no WSL2.",
            ["hint_mac"] = "Instale o Docker Desktop (docker.com) e inicie-o.",
            ["hint_linux"] = "Instale o Docker Engine (docs.docker.com/engine/install) e permita que seu usuário o use (grupo docker).",
            ["check_again"] = "Verificar novamente",
            ["disc_label"] = "Imagem de disco",
            ["disc_drop"] = "Arraste aqui New Super Mario Bros. Wii (EUA, Rev 1): .iso, .wbfs, .rvz, .wia ou uma pasta extraída",
            ["file_btn"] = "Arquivo…",
            ["folder_btn"] = "Pasta…",
            ["newer_label"] = "Newer (opcional)",
            ["newer_drop"] = "Arraste aqui Newer_W_1.30.zip de newerteam.com para compilar também Newer Super Mario Bros. Wii",
            ["icons_label"] = "Ícones (opcional)",
            ["icon_nsmbw"] = "Ícone do nsmbw.nro…",
            ["icon_newer"] = "Ícone do newer.nro…",
            ["icon_hint"] = "JPEG 256×256",
            ["out_label"] = "Pasta de saída",
            ["advanced"] = "Avançado",
            ["image_label"] = "Imagem de compilação",
            ["build"] = "Compilar",
            ["cancel"] = "Cancelar",
            ["open_out"] = "Abrir pasta de saída",
            ["pick_game_folder"] = "Jogo extraído (files/ e sys/)",
            ["not_disc"] = "Não é uma imagem de disco: {0}",
            ["not_zip"] = "Não é o zip do Newer: {0}",
            ["choose_out"] = "Escolha uma pasta de saída.",
            ["preparing"] = "Preparando…",
            ["downloading"] = "Baixando a imagem de compilação (uma vez, vários GB)…",
            ["download_failed"] = "Não foi possível baixar a imagem de compilação; veja o log.",
            ["building"] = "Compilando {0} em {1}",
            ["done"] = "Concluído em {0} min. Copie a pasta switch da pasta de saída para a raiz do seu cartão SD.",
            ["failed"] = "A compilação falhou (código de saída {0}); veja o log.",
            ["cancelled"] = "Cancelado.",
            ["cancelling"] = "Cancelando…",
            ["error"] = "Erro: {0}",
            ["step_start"] = "Etapa {0} de {1}: {2}…",
            ["step_done"] = "Etapa {0} de {1}: {2} concluída ({3} s)",
            ["step_failed"] = "Etapa {0} de {1}: {2} falhou",
            ["open_failed"] = "Não foi possível abrir a pasta: {0}",
            ["s_check game"] = "verificando o jogo",
            ["s_unpack game"] = "extraindo o jogo",
            ["s_newer game"] = "preparando o Newer",
            ["s_switch deps"] = "bibliotecas gráficas",
            ["s_translate"] = "traduzindo o código",
            ["s_switch build"] = "compilando",
            ["s_copy to output"] = "copiando para a pasta de saída",
        },
        ["ru"] = new()
        {
            ["intro"] = "Собирает New Super Mario Bros. Wii (и Newer) для модифицированной Nintendo Switch из вашего собственного диска. Никакие данные игры не покидают этот компьютер.",
            ["language"] = "Язык",
            ["docker_looking"] = "Поиск Docker…",
            ["docker_found"] = "✔ Docker {0}",
            ["docker_found_wsl"] = "✔ Docker {0} в WSL",
            ["docker_arm"] = " (Apple Silicon: сборка выполняется в эмуляции и занимает больше времени)",
            ["docker_missing"] = "Docker не найден или не запущен.",
            ["hint_windows"] = "Установите Docker Desktop (docker.com) и запустите его или Docker Engine в WSL2.",
            ["hint_mac"] = "Установите Docker Desktop (docker.com) и запустите его.",
            ["hint_linux"] = "Установите Docker Engine (docs.docker.com/engine/install) и разрешите своему пользователю доступ (группа docker).",
            ["check_again"] = "Проверить снова",
            ["disc_label"] = "Образ диска",
            ["disc_drop"] = "Перетащите сюда New Super Mario Bros. Wii (США, Rev 1): .iso, .wbfs, .rvz, .wia или распакованную папку",
            ["file_btn"] = "Файл…",
            ["folder_btn"] = "Папка…",
            ["newer_label"] = "Newer (необязательно)",
            ["newer_drop"] = "Перетащите сюда Newer_W_1.30.zip с newerteam.com, чтобы собрать и Newer Super Mario Bros. Wii",
            ["icons_label"] = "Значки (необязательно)",
            ["icon_nsmbw"] = "Значок nsmbw.nro…",
            ["icon_newer"] = "Значок newer.nro…",
            ["icon_hint"] = "JPEG 256×256",
            ["out_label"] = "Папка вывода",
            ["advanced"] = "Дополнительно",
            ["image_label"] = "Образ сборки",
            ["build"] = "Собрать",
            ["cancel"] = "Отмена",
            ["open_out"] = "Открыть папку вывода",
            ["pick_game_folder"] = "Распакованная игра (files/ и sys/)",
            ["not_disc"] = "Это не образ диска: {0}",
            ["not_zip"] = "Это не zip-архив Newer: {0}",
            ["choose_out"] = "Выберите папку вывода.",
            ["preparing"] = "Подготовка…",
            ["downloading"] = "Загрузка образа сборки (один раз, несколько ГБ)…",
            ["download_failed"] = "Не удалось загрузить образ сборки; см. журнал.",
            ["building"] = "Сборка {0} в {1}",
            ["done"] = "Готово за {0} мин. Скопируйте папку switch из папки вывода в корень SD-карты.",
            ["failed"] = "Сборка не удалась (код выхода {0}); см. журнал.",
            ["cancelled"] = "Отменено.",
            ["cancelling"] = "Отмена…",
            ["error"] = "Ошибка: {0}",
            ["step_start"] = "Шаг {0} из {1}: {2}…",
            ["step_done"] = "Шаг {0} из {1}: {2} — готово ({3} с)",
            ["step_failed"] = "Шаг {0} из {1}: {2} — ошибка",
            ["open_failed"] = "Не удалось открыть папку: {0}",
            ["s_check game"] = "проверка игры",
            ["s_unpack game"] = "распаковка игры",
            ["s_newer game"] = "подготовка Newer",
            ["s_switch deps"] = "графические библиотеки",
            ["s_translate"] = "перевод кода",
            ["s_switch build"] = "сборка",
            ["s_copy to output"] = "копирование в папку вывода",
        },
        ["ja"] = new()
        {
            ["intro"] = "お持ちのディスクから、改造済みの Nintendo Switch 用に New Super Mario Bros. Wii（と Newer）をビルドします。ゲームのデータがこのコンピューターの外に出ることはありません。",
            ["language"] = "言語",
            ["docker_looking"] = "Docker を探しています…",
            ["docker_found"] = "✔ Docker {0}",
            ["docker_found_wsl"] = "✔ Docker {0}（WSL）",
            ["docker_arm"] = "（Apple Silicon：ビルドはエミュレーションで動作するため時間がかかります）",
            ["docker_missing"] = "Docker が見つからないか、起動していません。",
            ["hint_windows"] = "Docker Desktop（docker.com）をインストールして起動するか、WSL2 に Docker Engine を入れてください。",
            ["hint_mac"] = "Docker Desktop（docker.com）をインストールして起動してください。",
            ["hint_linux"] = "Docker Engine（docs.docker.com/engine/install）をインストールし、ユーザーに使用を許可してください（docker グループ）。",
            ["check_again"] = "再確認",
            ["disc_label"] = "ディスクイメージ",
            ["disc_drop"] = "New Super Mario Bros. Wii（北米版、Rev 1）をここにドロップ：.iso、.wbfs、.rvz、.wia または展開済みフォルダー",
            ["file_btn"] = "ファイル…",
            ["folder_btn"] = "フォルダー…",
            ["newer_label"] = "Newer（任意）",
            ["newer_drop"] = "newerteam.com の Newer_W_1.30.zip をここにドロップすると Newer Super Mario Bros. Wii もビルドします",
            ["icons_label"] = "アイコン（任意）",
            ["icon_nsmbw"] = "nsmbw.nro のアイコン…",
            ["icon_newer"] = "newer.nro のアイコン…",
            ["icon_hint"] = "256×256 の JPEG",
            ["out_label"] = "出力フォルダー",
            ["advanced"] = "詳細設定",
            ["image_label"] = "ビルドイメージ",
            ["build"] = "ビルド",
            ["cancel"] = "キャンセル",
            ["open_out"] = "出力フォルダーを開く",
            ["pick_game_folder"] = "展開済みのゲーム（files/ と sys/）",
            ["not_disc"] = "ディスクイメージではありません：{0}",
            ["not_zip"] = "Newer の zip ではありません：{0}",
            ["choose_out"] = "出力フォルダーを選んでください。",
            ["preparing"] = "準備中…",
            ["downloading"] = "ビルドイメージをダウンロード中（初回のみ、数 GB）…",
            ["download_failed"] = "ビルドイメージをダウンロードできませんでした。ログを確認してください。",
            ["building"] = "{0} を {1} にビルド中",
            ["done"] = "{0} 分で完了しました。出力フォルダーの switch フォルダーを SD カードのルートにコピーしてください。",
            ["failed"] = "ビルドに失敗しました（終了コード {0}）。ログを確認してください。",
            ["cancelled"] = "キャンセルしました。",
            ["cancelling"] = "キャンセル中…",
            ["error"] = "エラー：{0}",
            ["step_start"] = "ステップ {0}/{1}：{2}…",
            ["step_done"] = "ステップ {0}/{1}：{2} 完了（{3} 秒）",
            ["step_failed"] = "ステップ {0}/{1}：{2} 失敗",
            ["open_failed"] = "フォルダーを開けませんでした：{0}",
            ["s_check game"] = "ゲームの確認",
            ["s_unpack game"] = "ゲームの展開",
            ["s_newer game"] = "Newer の準備",
            ["s_switch deps"] = "グラフィックライブラリ",
            ["s_translate"] = "コードの変換",
            ["s_switch build"] = "ビルド",
            ["s_copy to output"] = "出力フォルダーへのコピー",
        },
        ["ko"] = new()
        {
            ["intro"] = "직접 가진 디스크로 개조된 Nintendo Switch용 New Super Mario Bros. Wii(및 Newer)를 빌드합니다. 게임 데이터는 이 컴퓨터 밖으로 나가지 않습니다.",
            ["language"] = "언어",
            ["docker_looking"] = "Docker 찾는 중…",
            ["docker_found"] = "✔ Docker {0}",
            ["docker_found_wsl"] = "✔ Docker {0} (WSL)",
            ["docker_arm"] = " (Apple Silicon: 빌드가 에뮬레이션으로 실행되어 시간이 더 걸립니다)",
            ["docker_missing"] = "Docker를 찾을 수 없거나 실행 중이 아닙니다.",
            ["hint_windows"] = "Docker Desktop(docker.com)을 설치하고 실행하거나 WSL2에 Docker Engine을 설치하세요.",
            ["hint_mac"] = "Docker Desktop(docker.com)을 설치하고 실행하세요.",
            ["hint_linux"] = "Docker Engine(docs.docker.com/engine/install)을 설치하고 사용자에게 사용 권한을 주세요(docker 그룹).",
            ["check_again"] = "다시 확인",
            ["disc_label"] = "디스크 이미지",
            ["disc_drop"] = "New Super Mario Bros. Wii(북미판, Rev 1)를 여기에 끌어다 놓으세요: .iso, .wbfs, .rvz, .wia 또는 추출한 폴더",
            ["file_btn"] = "파일…",
            ["folder_btn"] = "폴더…",
            ["newer_label"] = "Newer (선택)",
            ["newer_drop"] = "newerteam.com의 Newer_W_1.30.zip을 끌어다 놓으면 Newer Super Mario Bros. Wii도 빌드합니다",
            ["icons_label"] = "아이콘 (선택)",
            ["icon_nsmbw"] = "nsmbw.nro 아이콘…",
            ["icon_newer"] = "newer.nro 아이콘…",
            ["icon_hint"] = "256×256 JPEG",
            ["out_label"] = "출력 폴더",
            ["advanced"] = "고급",
            ["image_label"] = "빌드 이미지",
            ["build"] = "빌드",
            ["cancel"] = "취소",
            ["open_out"] = "출력 폴더 열기",
            ["pick_game_folder"] = "추출한 게임 (files/ 및 sys/)",
            ["not_disc"] = "디스크 이미지가 아닙니다: {0}",
            ["not_zip"] = "Newer zip이 아닙니다: {0}",
            ["choose_out"] = "출력 폴더를 선택하세요.",
            ["preparing"] = "준비 중…",
            ["downloading"] = "빌드 이미지 다운로드 중(최초 한 번, 수 GB)…",
            ["download_failed"] = "빌드 이미지를 다운로드할 수 없습니다. 로그를 확인하세요.",
            ["building"] = "{0}을(를) {1}에 빌드 중",
            ["done"] = "{0}분 만에 완료. 출력 폴더의 switch 폴더를 SD 카드 최상위에 복사하세요.",
            ["failed"] = "빌드에 실패했습니다(종료 코드 {0}). 로그를 확인하세요.",
            ["cancelled"] = "취소되었습니다.",
            ["cancelling"] = "취소 중…",
            ["error"] = "오류: {0}",
            ["step_start"] = "{1}단계 중 {0}단계: {2}…",
            ["step_done"] = "{1}단계 중 {0}단계: {2} 완료({3}초)",
            ["step_failed"] = "{1}단계 중 {0}단계: {2} 실패",
            ["open_failed"] = "폴더를 열 수 없습니다: {0}",
            ["s_check game"] = "게임 확인",
            ["s_unpack game"] = "게임 추출",
            ["s_newer game"] = "Newer 준비",
            ["s_switch deps"] = "그래픽 라이브러리",
            ["s_translate"] = "코드 변환",
            ["s_switch build"] = "빌드",
            ["s_copy to output"] = "출력 폴더로 복사",
        },
        ["zh"] = new()
        {
            ["intro"] = "用你自己的光盘，为已改机的 Nintendo Switch 构建 New Super Mario Bros. Wii（以及 Newer）。游戏数据不会离开这台电脑。",
            ["language"] = "语言",
            ["docker_looking"] = "正在查找 Docker…",
            ["docker_found"] = "✔ Docker {0}",
            ["docker_found_wsl"] = "✔ Docker {0}（WSL）",
            ["docker_arm"] = "（Apple Silicon：构建以模拟方式运行，耗时更长）",
            ["docker_missing"] = "未找到 Docker 或 Docker 未运行。",
            ["hint_windows"] = "请安装并启动 Docker Desktop（docker.com），或在 WSL2 中安装 Docker Engine。",
            ["hint_mac"] = "请安装并启动 Docker Desktop（docker.com）。",
            ["hint_linux"] = "请安装 Docker Engine（docs.docker.com/engine/install），并允许你的用户使用它（docker 组）。",
            ["check_again"] = "重新检查",
            ["disc_label"] = "光盘镜像",
            ["disc_drop"] = "将 New Super Mario Bros. Wii（美版，Rev 1）拖到这里：.iso、.wbfs、.rvz、.wia 或已解包的文件夹",
            ["file_btn"] = "文件…",
            ["folder_btn"] = "文件夹…",
            ["newer_label"] = "Newer（可选）",
            ["newer_drop"] = "将 newerteam.com 的 Newer_W_1.30.zip 拖到这里，同时构建 Newer Super Mario Bros. Wii",
            ["icons_label"] = "图标（可选）",
            ["icon_nsmbw"] = "nsmbw.nro 图标…",
            ["icon_newer"] = "newer.nro 图标…",
            ["icon_hint"] = "256×256 JPEG",
            ["out_label"] = "输出文件夹",
            ["advanced"] = "高级",
            ["image_label"] = "构建镜像",
            ["build"] = "构建",
            ["cancel"] = "取消",
            ["open_out"] = "打开输出文件夹",
            ["pick_game_folder"] = "已解包的游戏（files/ 和 sys/）",
            ["not_disc"] = "不是光盘镜像：{0}",
            ["not_zip"] = "不是 Newer 的 zip：{0}",
            ["choose_out"] = "请选择输出文件夹。",
            ["preparing"] = "正在准备…",
            ["downloading"] = "正在下载构建镜像（仅首次，数 GB）…",
            ["download_failed"] = "无法下载构建镜像；请查看日志。",
            ["building"] = "正在将 {0} 构建到 {1}",
            ["done"] = "用时 {0} 分钟完成。请将输出文件夹中的 switch 文件夹复制到 SD 卡根目录。",
            ["failed"] = "构建失败（退出代码 {0}）；请查看日志。",
            ["cancelled"] = "已取消。",
            ["cancelling"] = "正在取消…",
            ["error"] = "错误：{0}",
            ["step_start"] = "第 {0}/{1} 步：{2}…",
            ["step_done"] = "第 {0}/{1} 步：{2} 完成（{3} 秒）",
            ["step_failed"] = "第 {0}/{1} 步：{2} 失败",
            ["open_failed"] = "无法打开文件夹：{0}",
            ["s_check game"] = "检查游戏",
            ["s_unpack game"] = "解包游戏",
            ["s_newer game"] = "准备 Newer",
            ["s_switch deps"] = "图形库",
            ["s_translate"] = "转换代码",
            ["s_switch build"] = "构建",
            ["s_copy to output"] = "复制到输出文件夹",
        },
    };

    /// <summary>A build step's name from the image ("translate newer") in the current language.</summary>
    public static string Step(string step)
    {
        foreach (var known in new[] { "check game", "unpack game", "newer game", "switch deps", "copy to output" })
        {
            if (step == known) return T("s_" + known);
        }
        foreach (var known in new[] { "translate", "switch build" })
        {
            if (step.StartsWith(known + " ")) return $"{T("s_" + known)} ({step[(known.Length + 1)..]})";
        }
        return step;
    }

    /// <summary>For tests: every language has every English key.</summary>
    public static IEnumerable<string> MissingKeys() =>
        (from lang in Texts from key in Texts["en"].Keys where !lang.Value.ContainsKey(key) select $"{lang.Key}: {key}")
        .Concat(from code in Languages.Select(l => l.Code)
                from key in Wizard["en"].Keys
                where !Wizard.TryGetValue(code, out var w) || !w.ContainsKey(key)
                select $"{code}: {key} (wizard)");
}
