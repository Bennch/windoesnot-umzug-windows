# WinDoesNot Setup: Portierungsstand

## Bestand

- Lösung `Igloo.sln`: WPF-Oberfläche (`src/Igloo.App`), Katalog/Plugins (`Igloo.Core`), ISO-Download (`Igloo.Iso`), Windows-Prüfung und Direktinstallation (`Igloo.Preflight`), USB-Schreiber (`Igloo.UsbWriter`), Datenübernahme (`Igloo.Migration`), Tests.
- `distros/<id>/distro.json` enthält Name, Status, ISO-URL und Hash. `DistroLoader` lädt alle Verzeichnisse; `DistroRegistry` lädt optionale DLL-Plugins. Die WPF-Auswahl `DistroSelectionViewModel` zeigt den Katalog, `MainWindowViewModel` führt durch Prüfung, ISO, Migration, Datenträger, Staging und Installation/USB.
- Eine Katalogdefinition allein reicht für die Direktinstallation nicht. `IDistroPlugin` muss Installerkonfiguration, Agent-Payload und Boot-Spezifikation liefern. Die früheren Plugins waren auf andere Distributionen zugeschnitten und sind aus der Solution entfernt. Das WinDoesNot-Profil bleibt `coming-soon`.
- Der ISO-Dienst lädt über HTTPS und vergleicht SHA-256; vorhandene GPG-Prüfung ist optional und distributionsabhängig. Die USB-Funktion schreibt die ISO roh auf `PhysicalDrive`, passt GRUB an und legt per `diskpart.exe` eine OEMDRV-Partition für Migrationsdaten an. Die Direktinstallation verkleinert NTFS, legt Partitionen per `diskpart` an, kopiert EFI/GRUB-Dateien und Staging-Daten und setzt den UEFI-Startpfad. Das ist ein Eingriff in Partitionstabelle und Boot.
- Datenübernahme: Ordner-Staging, Browser (Firefox/Chromium), WLAN, Tastatur, Hintergrund und weitere Einstellungen sind im Code angelegt. `FileStagingService` überspringt Reparse Points. Windows Downloads wird aus dem Downloads-Known-Folder-Eintrag (`User Shell Folders`, GUID `{374DE290-123F-4565-9164-39C4925E467B}`) gelesen, damit Umleitungen berücksichtigt werden.
- Übergabe: `WinDoesNotHandoff/manifest.json` wird zuletzt geschrieben, die Datei ist auf 64 KiB begrenzt, Profile werden exakt gegen vorhandene Verzeichnisse geprüft und nur die sieben bekannten v1-Arten sind zulässig. WLAN-XML wird nur nach gesetzter Einwilligung exportiert (`netsh wlan export profile key=clear`); Dateien heißen `WLAN-<bereinigter Name>.xml`, mit Kollisionssuffix nur wenn nötig. Chromium-CSV-Export ist nicht implementiert und wird nicht erzeugt.
- Agent-Vertrag: `kind` bleibt der kanonische englische v1-Name. `targetRelativePath` ist relativ zum Linux-Home und muss `windoesnot-user-dirs` folgen: EN `Documents`, `Pictures`, `Music`, `Videos`, `Downloads`, `Desktop`; DE `Dokumente`, `Bilder`, `Musik`, `Videos`, `Downloads`, `Schreibtisch`. Agent-Staging darf das Ziel nicht aus dem Windows-Quellordner ableiten.
- `website/content/releases.json` hat `version` und `iso.en`/`iso.de` mit `url`, `sha256`, `bytes`, `sha256_url`, `md5_url`. Die aktuelle Veröffentlichung ist dort bereits sprachspezifisch; Werte dürfen nicht in den Client kopiert werden.

## Entscheidungen

- WinDoesNot bleibt einziges Installationsziel. Direkte Dual-Boot-Installation erst freigeben, wenn WinDoesNot-Calamares und UEFI-Startübergabe mit dem Plugin tatsächlich funktionieren.
- Das Veröffentlichungsmanifest soll von `https://windoesnot.me/releases.json` geladen werden. Ohne Netz nur eine zuvor erfolgreich geladene und validierte lokale Kopie verwenden; ohne Kopie Download sperren und eine vorhandene ISO nur nach lokal bekanntem SHA-256 akzeptieren. MD5 dient höchstens der Kompatibilität, nicht der Vertrauensprüfung.
- Schritt 2 ist teilweise umgesetzt: Das einzige Profil bleibt `coming-soon`, weil noch kein WinDoesNot-Plugin und kein belegter Calamares/UEFI-Übergang existiert. Der bestehende Assistent erlaubt damit absichtlich noch keinen ISO-Download oder Datenträgereingriff. Die `iso.downloadUrl` im statischen Profil ist nur die Release-JSON-Adresse, keine ISO; erst `WinDoesNotReleaseFeed` setzt eine echte ISO-URL und SHA-256 ein.
- Der vorhandene iGloo-UEFI-Pfad verwendet GRUB/EFI-Binaries aus der jeweiligen ISO und setzt den Bootpfad über die Firmware; rEFInd, systemd-boot und Limine werden in diesem Windows-Werkzeug derzeit nicht eingerichtet. Für WinDoesNot ist auch der GRUB-Pfad noch unbestätigt.
- Schritt 3: Dunkles und helles WPF-Theme mit WinDoesNot-Orange und Markenbild. Ein Windows-Programmsymbol ist eingebunden. Darstellung unter Windows ist noch nicht geprüft.

## Erledigt

- `WINDOESNOT-PORT.md`: Schritt 1, Bestandsaufnahme und Sicherheitsgrenze dokumentiert.
- `distros/windoesnot/distro.json`, `logo/*`, `distros/_schema/distro.schema.json`: einziges Ziel, Bild aus WinDoesNot-Brand-Assets, Schema um Release-Quelle ergänzt.
- `distros/` und `Igloo.sln`: alte Distributionsprofile samt vier Plugin-Projekten aus der Solution entfernt. `_shared` ist noch als historische technische Ressource vorhanden.
- `src/Igloo.Core/Plugins/{DistroLoader,DistroRegistry,WinDoesNotReleaseFeed}.cs`, `src/Igloo.App/App.xaml.cs`: Laufzeitkatalog auf WinDoesNot begrenzt; Release-JSON über HTTPS mit 10-Sekunden-Timeout, en/de-Wahl, Prüfung von Version, Dateiname, Domain, Hash, Größe und Sidecar-URLs, validierter lokaler Cache als Offline-Fallback. `DistroRecommender.cs` kennt nur WinDoesNot.
- `tests/Igloo.Core.Tests/{DistroLoaderTests,WinDoesNotReleaseFeedTests}.cs`, `tests/Igloo.App.Tests/DistroRecommenderTests.cs`: betroffene Tests auf das einzelne Ziel und die Release-Feldprüfung angepasst; nicht ausgeführt.
- `src/Igloo.App/ViewModels/RemainingPagesDesignData.cs`: alte Beispiel-Distributionen und persönliche Beispielpfade entfernt.
- `README.md`, `distros/README.md`: aktuellen, bewusst gesperrten Entwicklungsstand beschrieben. `distros/_shared/grub-theme` mit fremden Distro-Icons entfernt.
- `src/Igloo.App/Themes/IglooTheme.xaml`, `MainWindow.xaml`, `Views/{WelcomePage,FluentMessageBox,UsbWriterPage}.xaml`, `Assets/PNG/windoesnot-logo-hell.png`, `Igloo.App.csproj`: Titel, erste sichtbare Texte, Palette, Schrift und Logo ersetzt; altes Willkommensbild entfernt.

## Sicherer Ablauf für ISO, USB und Dual Boot (Konzept)

1. Unter Windows ein aktuelles Backup auf einem anderen Laufwerk erstellen und die Wiederherstellung prüfen. BitLocker-Wiederherstellungsschlüssel außerhalb des PCs sichern. Geräteschutz, Schnellstart, Ruhezustand, UEFI und freien Speicher prüfen. Bei unklarem Zustand stoppen.
2. Veröffentlichungsdaten über HTTPS laden oder eine bereits validierte Kopie nutzen. ISO nur bei passendem Dateinamen, Größe und SHA-256 akzeptieren. Ohne vertrauenswürdigen Hash weder Download noch USB-Schreiben anbieten.
3. USB-Ziel anhand Größe und Gerätename erneut bestätigen. Ausschließlich das gewählte Wechsellaufwerk beschreiben. Daten darauf werden gelöscht. Danach ISO/USB-Prüfung dokumentieren und WinDoesNot vom Stick starten.
4. Dual Boot ausschließlich im WinDoesNot-Livesystem mit geprüftem Calamares-Ablauf anbieten. Windows-Partition und EFI-Partition anhand stabiler Gerätekennung erneut zuordnen. Backup und BitLocker-Status vor jeder Partitionsänderung bestätigen. Keine automatische GRUB/OEMDRV-Übernahme aus alten Plugins.
5. Vor Freigabe in einer Windows-VM mit UEFI, Windows und BitLocker-Szenarien prüfen: ISO-Start, USB-Start, Partitionsvorschau, Abbruch, Installation, Windows- und Linux-Neustart, Bootmenü, Datenintegrität und Wiederherstellung. Auch reale Hardware mit Secure Boot und verschiedenen Laufwerkslayouts prüfen.

Risiken: Falsches Laufwerk, Datenverlust beim Verkleinern oder Überschreiben, gesperrte BitLocker-Daten, Schnellstart/NTFS-Inkonsistenz und nicht startfähige EFI-Einträge. Der vorhandene iGloo-Installationscode ist dafür kein Freigabenachweis. `coming-soon` bleibt gesetzt; kein alter Pluginpfad wird aktiviert.

## Erledigt nach Lauf 2

- Schritt 2: Historische iGloo-Dokumente gekennzeichnet, alte Beispiel-Distributionen aus Design-Daten entfernt. Technische `Igloo.*`-Namen bleiben vorerst aus Kompatibilitätsgründen.
- Schritt 3: ICO aus den vorhandenen WinDoesNot-PNGs erstellt; helles Theme und dunkle Wortmarke ergänzt. Die App wählt Hell/Dunkel beim Start nach der Windows-App-Einstellung.
- Schritt 4/5: Feste sichtbare XAML-Texte in en/de-Ressourcen ausgelagert; Sicherheitswarnung ergänzt. Quellordner werden für Staging und Manifest anhand der gewählten Linux-Sprache EN/DE zugeordnet.
- Schritt 3b: Sicheres ISO/USB/Dual-Boot-Konzept dokumentiert. Installation bleibt gesperrt.
- Schritt 6: `NOTICE`, `COPYRIGHT` und `THIRD-PARTY-NOTICES.md` aktualisiert. Alte Funding-JSON entfernt; veraltete `publiccode.yml` entfernt, bis eine bestätigte Repository-Adresse vorliegt.
- Statische Prüfung: 29 XAML/XML-Projektdateien, 2 JSON-Dateien, 146 identische en/de-Schlüssel, 12 Solution-Projekte und referenzierte Dateien ohne Fehler geprüft. Keine alten Distributionsnamen in aktiven XAML-Texten und WinDoesNot-Profil.

## Offen/Nächste Schritte

1. Die festen ViewModel-Fortschritts-, Abbruch-, ISO- und Firmware-Meldungen sind in en/de-Ressourcen ausgelagert. Noch möglich sind englische, aus Windows-Diensten stammende technische Fehlerdetails; deren Darstellung ist in der Windows-UI zu prüfen.
2. Umgeleitete Known-Folder und Zielordnervertrag mit `windoesnot-user-dirs` in einer Windows/Linux-Integration prüfen. Gegenwärtig existiert kein WinDoesNot-Agent für die Übernahme.
3. .NET-Build und portable Tests erneut versuchen, sobald NuGet Restore im Sandbox-Shared-Mutex funktioniert. Windows-UI, ISO-Reader sowie USB-, Boot- und Installationstests bleiben offen. Erst danach eine Freigabe erwägen.

## Risiken/Ungetestet

- Kein `dotnet`-Build, kein Windows-Start und kein Boot-/Installtest. Statische Lektüre belegt keine funktionierende Installation.
- Das vorhandene USB-OEMDRV/GRUB-Verfahren und die direkte UEFI-Installation sind nicht für WinDoesNot verifiziert. Secure Boot, BitLocker und Schnellstart benötigen klare Sperren oder Warnungen.
- Historische Dokumente sind markiert. In aktiver Installationslogik bleiben technische Distro- und iGloo-Bezeichner; diese Pfade sind gesperrt. `WinDoesNotReleaseFeed` ist noch nicht kompiliert oder durch .NET-Tests abgesichert.
- Statische Prüfung: WinDoesNot-Manifest und Schema gültiges JSON; geänderte XAML/csproj-Dateien gültiges XML; 12 Solution-Projekte ohne fehlende Projektdatei; en/de der aktuellen Website-Release-Datei erfüllen die erwartete Namens-/Hash-/Sidecar-Struktur.
- Aus Diensten übernommene Fehlerdetails können technisch und englisch bleiben. Hell/Dunkel, Layout und sämtliche Windows-Pfade sind ohne Windows-Lauf nicht visuell oder funktional geprüft.

## Lauf 2 – Sicherheits- und Buildstatus (13.11.2026)

- Die Windows-App exportiert gespeicherte WLAN-Profile mit `key=clear` jetzt nur, wenn `IncludeWlanPasswords` ausdrücklich aktiviert wurde. Die Übergabe selbst nutzt einen injizierbaren Windows-Befehlsrunner; die XML-Ausgabe wird auf reguläre XML-Dateien begrenzt, Namen werden bereinigt und Kollisionen deterministisch suffixiert. `manifest.json` bleibt das letzte geschriebene Artefakt, maximal 64 KiB, mit festen Metadatenfeldern und ohne Credential-Felder. Profile müssen exakt einem tatsächlichen Ordner unter `Users` entsprechen; nur die sieben v1-Ordnerarten sind erlaubt. Chromium-Passwort-CSV wird weiterhin weder geschrieben noch automatisch angefordert.
- BitLocker-Aussetzung verwendet nun eine testbare Befehlsbeschreibung. Ohne bestätigte Einwilligung gibt es keinen `manage-bde`-Befehl; bei Bestätigung sind ausschließlich `-protectors -disable <SystemDrive> -RebootCount 1` vorgesehen. Die Abfrage der Schnellstart- und Ruhezustandswerte ist in eine plattformneutrale Auswertung ausgelagert.
- Der WinDoesNot-Eintrag bleibt `coming-soon`. Ein zentrales, getestetes Release-Gate bleibt `false`; Auswahl, Datenträger-Weitergang, direkte Installation, Partitionsänderung, Linux-Partitionsentfernung und USB-Schreiben werden zusätzlich auf ViewModel- bzw. Dienstebene abgefangen. SHA-256-Verifikation bleibt verpflichtend und HTTPS-Grenzen wurden nicht gelockert.
- Dynamische, fest formulierte ViewModel-Meldungen (Installations-/USB-Fortschritt und Abbruch, ISO-Prüfergebnis, Firmware-Neustart) liegen jetzt in den en/de-Ressourcen. `scripts/check-localization.py` prüft identische, eindeutige Schlüssel und auflösbare `T(...)`-Verweise.
- Die .NET-Werkzeuge liegen unter `build/host-tools/dotnet` (SDK 9.0.321). Trotz lokaler CLI-, NuGet-, HOME-, LOCALAPPDATA- und TMP-Pfade schlägt bereits `NuGet-Migrations` im Sandbox-Shared-Mutex vor Restore fehl (`EROFS`). Dadurch gibt es in diesem Lauf keinen Build und keinen ausgeführten .NET-Testnachweis. Die portablen Projekte sind Core, ISO und Migration; App/WPF, Preflight und UsbWriter benötigen Windows für Laufzeit-/UI-/Geräteprüfungen.
