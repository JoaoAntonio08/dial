# Crew Radio

Uma rádio no estilo GTA para o The Crew 2, tocando as minhas playlists do YouTube Music.

O jogo tem rádio, mas as estações cansam rápido. O Crew Radio roda por fora do jogo: abre o YouTube Music
num navegador interno escondido e desenha uma faixa de capas no topo da tela, que dá para controlar pelo
teclado ou pelo controle sem sair da corrida.

Ele não altera nenhum arquivo do jogo e não injeta nada no processo, por isso não dá problema com o BattlEye.
Também funciona com qualquer outro jogo em modo janela sem bordas.

## Instalação

1. Baixe o `CrewRadio.exe` na página de [Releases](../../releases) e coloque numa pasta qualquer.
2. Na primeira vez abre a janela do YouTube Music. Entre na sua conta e clique em **Pronto, esconder player**.
3. A partir daí o programa fica só no ícone ♪ perto do relógio.

Precisa do Windows 10 ou 11 com o [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)
(no Windows 11 ele já vem instalado).

No The Crew 2:

- **Opções → Vídeo → Janela sem bordas.** Em tela cheia exclusiva o Windows não deixa nada aparecer por cima.
- Zere o volume da rádio do jogo nas opções de áudio.

Para fechar, use **ícone ♪ → Sair**. Matar o processo pelo Gerenciador de Tarefas pode fazer a conta
deslogar na próxima vez.

## Controles

| Ação | Teclado | Controle (segurando Back) |
|---|---|---|
| Abrir / fechar a rádio | `NumPad0` ou `Ctrl+Alt+M` | Back + ↑ |
| Tocar / pausar | `NumPad5` | Back + ↓ |
| Próxima / anterior | `NumPad6` / `NumPad4` | Back + → / ← |
| Volume | `NumPad+` / `NumPad−` | Back + RB / LB |

Com a rádio aberta, as setas (ou `NumPad4`/`NumPad6`) trocam de playlist, `Enter` toca e `Esc` fecha.
No controle é A para tocar e B para fechar.

O Back é o botão de dois quadradinhos ao lado do botão Xbox (Share/Create no controle de PlayStation).
O NumLock precisa estar ligado para o NumPad funcionar.

### Sem o jogo receber o direcional

No modo padrão o programa só lê o controle, então o jogo também recebe o direcional. Se isso atrapalhar,
dá para usar uma camada no Steam Input:

1. Ícone ♪ → marque **Controle pelo Steam Input**.
2. Na Steam, abra o layout de controle do The Crew 2 e crie uma camada de ação chamada "Rádio".
3. Na camada: D-pad ↑ `NumPad 8`, ↓ `NumPad 2`, ← `NumPad 4`, → `NumPad 6`, RB `NumPad +`, LB `NumPad −`.
4. No layout normal, configure o Back para **segurar camada → Rádio**.

O passo a passo completo está em **ícone ♪ → Como configurar o Steam Input…**.

## Configurações

**Ícone ♪ → Editar atalhos e configurações** abre o `settings.json` (fica em `%APPDATA%\CrewRadio`).
Depois de salvar, clique em **Aplicar configurações editadas**.

- `Keys`: atalhos de cada comando, por exemplo `"Ctrl+Shift+F9"` ou `"NumPad7"`.
- `ControllerMode`: `"XInput"` (padrão), `"Steam"` ou `"Off"`.
- `ControllerModifier`: o botão que se segura no controle: `"Back"`, `"Start"`, `"LB+RB"`, `"LThumb"` ou `"RThumb"`.
- `OverlayPosition`: onde aparece o aviso de música nova: `"TopCenter"`, `"TopLeft"`, `"TopRight"` ou `"BottomCenter"`.
- `CardSeconds`: quanto tempo esse aviso fica na tela.
- `ExtraPlaylists`: playlists fixas no começo da rádio (podem ser de outras pessoas):
  `[{ "Name": "Pra correr", "Url": "https://music.youtube.com/playlist?list=PL..." }]`

## Problemas conhecidos

- Sem YouTube Music Premium os anúncios tocam normalmente. O aviso de música nova ignora os anúncios.
- Se uma playlist não começa, quase sempre a conta saiu do player. Abra o player pelo ícone ♪ e entre de novo.
- O log fica em `%APPDATA%\CrewRadio\log.txt`.

## Compilando

Precisa do [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet publish -c Release -o dist
```

Sai um único `dist\CrewRadio.exe`, já com o .NET dentro.

## Como funciona, por cima

- `PlayerWindow` hospeda o YouTube Music num WebView2. A janela fica fora da tela em vez de escondida,
  porque o Chromium congela páginas ocultas e a música parava na troca de faixa.
- `Bridge.js` é injetado na página e expõe play/pause, próxima, volume, a lista de playlists e o estado do player.
- `OverlayWindow` é uma janela transparente, sempre no topo e que deixa o clique passar. É nela que a faixa
  de capas e o aviso de música nova são desenhados (WPF puro).
- `HotkeyManager` e `ControllerPoller` cuidam do teclado (RegisterHotKey) e do controle (XInput).
- `LoginKeeper` guarda uma cópia criptografada (DPAPI) dos cookies da conta, porque o Google às vezes
  derruba a sessão quando o Windows desliga com o programa aberto.

## Licença

MIT. The Crew 2 é marca da Ubisoft e YouTube Music é marca do Google; este projeto não tem ligação com nenhuma das duas.
