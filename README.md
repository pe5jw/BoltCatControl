# BoltCatControl

**Moderne CAT control voor je transceiver**

BoltCatControl draait op de pc die direct aan de radio hangt. De app start zelf een lokale
[Hamlib](https://hamlib.github.io/) `rigctld` op de COM/USB-poort en praat daar via TCP mee.
Puur lokaal, geen remote. Wordt de seriële poort van de radio via het netwerk aangeboden
(RadioBridge, ser2net), dan kan BoltCatControl daar direct via TCP mee verbinden:
zie [Radio via TCP](#radio-via-tcp-radiobridge-ser2net).

```
[Transceiver]
      │
   COM/USB serieel
      │
  [rigctld lokaal]  ← gestart door BoltCatControl
      │ TCP :4532
  [BoltCatControl]
```

## Platform

| | |
|---|---|
| **Windows x64** | primair (desktop) |
| **Linux x64** | volledig ondersteund, zelfde codebase |
| **Raspberry Pi** | Pi 3/4/5 met Pi OS 64-bit (`linux-arm64`), of 32-bit (`linux-arm`) |
| **Stack** | .NET 10, Avalonia 11 (puur C#, geen AXAML) |
| **CAT** | Hamlib `rigctld` (meegeleverd, 600+ radio's) |

## Projectstructuur

```
BoltCatControl.slnx
src/
  BoltCat.Core/      CAT logica zonder UI (rigctld client, state, poller)
  BoltCatControl/    Avalonia desktop app
tests/
  BoltCat.Core.Tests/  tests met een nep-rigctld (draaien in GitHub Actions)
  BoltCatControl.UiTests/  GUI headless renderen → screenshots (CI artifact)
tools/
  BoltCat.Test/        console testprogramma voor een echte radio
```

## Testen met een radio

`BoltCat.Test` zit in de build-zips (`BoltCat.Test-…-win-x64.zip`), met rigctld
(Hamlib) erbij in de map `hamlib`. Je hoeft niets apart te installeren:

```
BoltCat.Test --rig ft-897d --com COM3 --baud 4800
BoltCat.Test --list 897                   radio's opzoeken
```

`--baud` moet gelijk zijn aan de CAT RATE in het menu van de radio. Draait er al
een rigctld op poort 4532, dan wordt die gebruikt. Je ziet live frequentie, mode,
PTT en S-meter; typ `help` voor de commando's (`f 7.074`, `m LSB`, `tx`, `rx`,
`toggle`, `split on`, `bench`, `raw …`).

Linux: installeer rigctld via `sudo apt install libhamlib-utils`.

## MIDI

*Instellingen → MIDI* werkt zoals in BoltSDR: één lijst commando's, per commando **Leer · Bewerk · ✕**.

1. Kies je controller bij **Apparaat**.
2. Klik bij een commando op **Leer** en beweeg de knop op je controller (draaien of indrukken).
   Daarna opent meteen **Bewerk** met de gevonden knop ingevuld. Controleer en klik op **Opslaan**.
3. **✕** wist de koppeling. Eén knop per commando, één commando per knop.

Commando's, in groepen:

| Groep | Commando's |
|---|---|
| Afstemmen | VFO afstemmen (encoder of draaiknop), VFO 1 stap omhoog/omlaag, stapgrootte wisselen |
| Band | band omhoog/omlaag, elke band direct (160m–70cm) |
| Mode | volgende mode, USB, LSB, CW, AM, FM, DATA |
| VFO A / B | split, A↔B, A→B |
| Zenden | PTT (vasthouden of aan/uit) |

**Bewerk** — per koppeling:

| Veld | Betekenis |
|---|---|
| Commando | wat de knop doet (hier ook te wijzigen) |
| MIDI signaal | CC of noot, kanaal, nummer; **Opnieuw leren** vult ze opnieuw in |
| Type | Knop, Encoder (eindeloos draaien) of Draaiknop / schuif (0–127) |
| Modus | alleen PTT: vasthouden = zenden (momentary) of druk aan / druk uit (toggle) |
| Middenwaarde | encoder: midden 64 (63/65), midden 65 (64/66), 1/127 of 1/65 |
| Richting omkeren | links en rechts verwisselen |
| Stapfactor | 1000 = 1× de afstemstap uit het hoofdvenster, 500 = half, 2000 = dubbel |
| Pulsen per stap | 1 = elke puls een stap, 3 = drie klikjes voor één stap (fijn afstemmen met een grote knop) |
| Throttle ms | VFO: stappen binnen deze tijd samen naar de radio; 20 = vloeiend, 50 = rustiger, 0 = direct |
| Zones | afwijking van het midden → vermenigvuldiger, met **+ zone** en **✕**. Standaard t/m 12 → ×1, t/m 30 → ×4, verder → ×10. Bij ×1 gelden de pulsen per stap; geen zones = de afwijking zelf |

Een encoder of draaiknop op *omhoog* (VFO of band) doet linksom *omlaag*; op een ander commando
werkt alleen rechtsom.

**Profielen**: bewaar de koppelingen per controller (*Nieuw*, *Opslaan*, *Verwijder*) en wissel
met de keuzelijst. **Export / Import** schrijft of leest de koppelingen als JSON-bestand.
De **monitor** toont live de laatste 30 berichten van de controller.

Instellingen van v0.2.3 en eerder (VFO-knop, PTT-knop, MIDI-knoppen) worden vanzelf omgezet.
Windows: elk MIDI apparaat; Linux: ALSA raw MIDI (`/dev/snd/midiC*D*`, gebruiker in de groep `audio`).

## Bouwen

```
dotnet build
dotnet run --project src/BoltCatControl
```

Release-build (self-contained):

```
dotnet publish src/BoltCatControl -r win-x64   --self-contained -c Release -o out/win-x64
dotnet publish src/BoltCatControl -r linux-x64 --self-contained -c Release -o out/linux-x64
```

## Downloaden

De nieuwste build van `main` staat altijd in de pre-release
[latest](https://github.com/pe5jw/BoltCatControl/releases/tag/latest), zonder inloggen:

```
wget https://github.com/pe5jw/BoltCatControl/releases/download/latest/BoltCatControl-linux-x64.zip
wget https://github.com/pe5jw/BoltCatControl/releases/download/latest/BoltCatControl-win-x64.zip
```

Raspberry Pi (Pi OS): `uname -m` geeft `aarch64` → `BoltCatControl-linux-arm64.zip`,
`armv7l` → `BoltCatControl-linux-arm.zip`.

```
wget https://github.com/pe5jw/BoltCatControl/releases/download/latest/BoltCatControl-linux-arm64.zip
unzip BoltCatControl-linux-arm64.zip && cd BoltCatControl && ./BoltCatControl
```

Linux: ontbreekt rigctld, dan biedt BoltCatControl zelf aan om Hamlib te installeren
(apt, dnf, pacman, zypper; wachtwoord via het systeemvenster of een terminal), en ook om je
gebruiker toegang te geven tot de seriële poort (groep `dialout`). Windows: Hamlib zit erbij.

## Snelkoppelingen

De zips hebben geen installer. In *Instellingen → Weergave → Snelkoppelingen* maakt
BoltCatControl zelf een snelkoppeling met het BoltCatControl-icoon:

- **Windows:** op het bureaublad en/of in het Startmenu
- **Linux / Raspberry Pi:** in het programmamenu (`~/.local/share/applications`) en/of op het bureaublad

Verplaats je de map van BoltCatControl, maak de snelkoppeling dan opnieuw.

## Radio via TCP (RadioBridge, ser2net)

Hangt de radio aan een andere computer die de seriële poort als TCP-poort aanbiedt, dan
verbindt BoltCatControl daar direct mee. Er is geen com0com of virtuele COM-poort nodig.

```
[Transceiver] ── USB ── [server: RadioBridge / ser2net :5001] ══ netwerk ══ [rigctld -r host:5001] ── [BoltCatControl]
```

In *Instellingen → Radio → Verbinding*:

1. Kies **TCP (netwerk)**.
2. Vul het **Adres** van de server in (IP of naam, bijv. `192.168.2.102`) en de **Poort** (bijv. `5001`).
   Plakken als `192.168.2.102:5001` in het adresveld mag ook.
3. Kies je radio, klik op **Opslaan** en daarna in het hoofdvenster op **Verbinden**.

De baudrate wordt ingesteld op de server, waar de radio aan de USB-kabel hangt. De server moet de
bytes van de seriële poort ongewijzigd doorgeven (ruwe TCP); RadioBridge en ser2net doen dat.
PTT gaat via CAT; PTT via RTS/DTR gaat niet over TCP.

Testen zonder de app:

```
BoltCat.Test --rig ft-897d --com 192.168.2.102:5001
rigctl -m 1043 -r 192.168.2.102:5001 f
```

## Windows: virtuele COM-poort (com0com)

Alleen nodig voor programma's die geen TCP kunnen. BoltCatControl kan
[direct via TCP](#radio-via-tcp-radiobridge-ser2net) verbinden.

Hangt de radio niet aan deze pc, maar komt CAT binnen via een programma dat een seriële
poort over het netwerk doorgeeft (bijvoorbeeld RadioBridge), dan heb je op Windows een
virtueel COM-poortpaar nodig. [com0com](https://sourceforge.net/projects/com0com/) maakt twee
poorten die met elkaar verbonden zijn, net als een null-modemkabel: wat op COM10 wordt
geschreven komt op COM11 binnen, en andersom. BoltCatControl gebruikt COM11 als een gewone
COM-poort.

```
[netwerk-programma] ── COM10 ══ com0com ══ COM11 ── [rigctld] ── TCP :4532 ── [BoltCatControl]
```

### Downloaden

Neem de **ondertekende** versie 2.2.2.0 voor 64-bit Windows:

- <https://sourceforge.net/projects/com0com/files/com0com/2.2.2.0/> → `com0com-2.2.2.0-x64-fre-signed.zip`

Windows 10/11 laadt geen niet-ondertekende drivers. Met de verkeerde versie staan de poorten
in Apparaatbeheer met een geel uitroepteken (Code 52) en werken ze niet.

### Installeren

1. Pak de zip uit en start de setup met rechtsklik → **Als administrator uitvoeren**.
2. Open daarna, ook als administrator, **Start → com0com → Setup Command Prompt**.
3. Maak een paar met gewone COM-namen. Kies nummers die nog vrij zijn
   (kijk in Apparaatbeheer → *Poorten (COM & LPT)*):
   ```
   install PortName=COM10 PortName=COM11
   ```
   Heeft de setup al een paar `CNCA0`/`CNCB0` gemaakt, hernoem dat dan:
   ```
   change CNCA0 PortName=COM10
   change CNCB0 PortName=COM11
   ```
   Met `list` zie je welke paren er zijn. Het grafische **Setup**-venster van com0com kan
   hetzelfde: vul bij beide poorten de naam in en klik op *Apply*.
4. Controleer in Apparaatbeheer dat COM10 en COM11 zonder uitroepteken onder
   *com0com - serial port emulators* staan.

### Instellen

| Waar | Instelling |
|---|---|
| Netwerk-programma (bijv. RadioBridge client) | COM10 |
| BoltCatControl → *Instellingen → Radio* | COM-poort **COM11** (klik op vernieuwen als hij er niet bij staat), model = je echte radio |
| Baud | gelijk aan de CAT RATE van de radio; de echte snelheid wordt ingesteld waar de radio aan de USB-kabel hangt |

Start eerst het netwerk-programma en daarna BoltCatControl → **Verbinden**.
Testen kan ook met `BoltCat.Test --rig ft-897d --com COM11 --baud 9600`.

Over een tragere verbinding is de radio wat langzamer. Laat dan *Cache automatisch aanpassen*
(tab *Weergave*) aan, dan past BoltCatControl de Hamlib-cache zelf aan als de radio niet op
tijd antwoordt. PTT gaat via CAT; PTT via RTS/DTR hangt af van wat het netwerk-programma
doorgeeft.

### Andere programma's tegelijk

rigctld laat meerdere programma's tegelijk toe, daar is geen extra COM-poort voor nodig.
Kies in WSJT-X, JTDX, fldigi of Log4OM als radio **Hamlib NET rigctl** met adres
`127.0.0.1:4532`. Een programma dat alleen een COM-poort kent, kan via `rigctlcom`
(zit in de map `hamlib`) en een tweede com0com-paar, bijv. COM12/COM13. `rigctlcom` doet zich
dan voor als een Kenwood TS-2000:

```
hamlib\rigctlcom -m 2 -r 127.0.0.1:4532 -R COM12 -S 9600
```

Stel in dat programma een Kenwood TS-2000 in op COM13, 9600 baud.

## Releases

Elke push naar `main` wordt door GitHub Actions gebouwd voor Windows en Linux.
Een tag `v*` (bijv. `v0.1.0`) maakt een GitHub release met de zips:

```
git tag v0.1.0
git push origin v0.1.0
```

## Roadmap (MVP)

- [x] Project setup
- [x] `BoltCat.Core` — `RigctldClient`, `RigState`, `RigPoller`
- [x] rigctld auto-start (meegeleverd voor Windows, systeem-rigctld op Linux)
- [x] MVP GUI — VFO A/B, mode, PTT, A↔B / A→B / Split, band, S-meter, status
- [x] JSON configuratie — radio, COM poort, baud, cache, band-geheugen, thema
- [x] MIDI fase 1 — VFO encoder + PTT (leren, live monitor)
- [x] Kleurthema's — Amber, Cyan, Green (BoltSDR) en Red (nachtzicht), Orange, Blue, Purple, Magenta, Mono; kiezen rechtsboven

73 de PE5JW
