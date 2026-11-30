# Dial

Uma rádio no estilo GTA para o PC inteiro. Uma faixa de capas aparece no topo da tela e dá para trocar
de playlist, pular música e mexer no volume pelo teclado ou pelo controle, sem sair do que você está
fazendo: no jogo, no trabalho, em qualquer janela.

Começou como uma rádio para o The Crew 2. Como ele não mexe em jogo nenhum e só desenha por cima da tela,
acabou servindo para qualquer coisa: Forza, The Crew Motorfest, ou só ouvir música trabalhando.

## Serviços

Na primeira vez o Dial pergunta de onde vem a música. Dá para trocar depois em **ícone ♪ → Trocar app de música…**.

| Serviço | Como funciona | Playlists no menu |
|---|---|---|
| YouTube Music | Toca dentro do Dial, num navegador interno escondido | Sim |
| Deezer | Toca dentro do Dial | Sim |
| SoundCloud | Toca dentro do Dial | Sim, com as curtidas |
| Spotify | Controla o app do Spotify instalado no PC | Sim, conectando a Web API (opcional) |
| Apple Music | Controla o app Apple Music (ou o iTunes) instalado no PC | Não |

Spotify e Apple Music usam proteção de conteúdo que não roda num navegador embutido, por isso o Dial
conversa com os apps oficiais pelos controles de mídia do Windows (o mesmo caminho das teclas de mídia do
teclado). Tocar, pausar, pular, o aviso de música nova e o volume funcionam do mesmo jeito.

### Playlists do Spotify

Para escolher playlists do Spotify pelo menu, o Spotify exige um app de desenvolvedor de cada pessoa. É grátis:

1. Em [developer.spotify.com/dashboard](https://developer.spotify.com/dashboard), clique em **Create app**.
2. Em **Redirect URIs** coloque `http://127.0.0.1:47823/callback` e marque **Web API**.
3. Copie o **Client ID** e cole na tela do Dial (aparece logo depois de escolher o Spotify, ou em
   **ícone ♪ → Conectar playlists do Spotify…**).

O login é feito no navegador, pelo fluxo PKCE: o Dial não vê a sua senha e não guarda segredo nenhum.
O token fica protegido pelo Windows (DPAPI). Mandar o Spotify tocar uma playlist pela Web API pede o
Premium; sem ele, o Dial abre a playlist no app para você dar play.

## Instalação

1. Baixe o `Dial.exe` na página de [Releases](../../releases) e coloque numa pasta qualquer.
2. Escolha o serviço. Nos que tocam dentro do Dial, entre na sua conta e clique em **Pronto, esconder**.
3. A partir daí o programa fica só no ícone perto do relógio. Ele também cria um atalho no Menu Iniciar,
   então depois é só digitar "Dial" na busca do Windows para abrir.

Precisa do Windows 10 ou 11 com o [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)
(no Windows 11 ele já vem instalado).

Nos jogos:

- Use **janela sem bordas**. Em tela cheia exclusiva o Windows não deixa nada aparecer por cima.
- Zere o volume da rádio do próprio jogo.
- O Dial não altera arquivos do jogo e não injeta nada no processo, então não esbarra em anti-cheat como o BattlEye.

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
2. Na Steam, abra o layout de controle do jogo e crie uma camada de ação chamada "Rádio".
3. Na camada: D-pad ↑ `NumPad 8`, ↓ `NumPad 2`, ← `NumPad 4`, → `NumPad 6`, RB `NumPad +`, LB `NumPad −`.
4. No layout normal, configure o Back para **segurar camada → Rádio**.

O passo a passo completo está em **ícone ♪ → Como configurar o Steam Input…**.

## Configurações

**Ícone ♪ → Editar atalhos e configurações** abre o `settings.json` (fica em `%APPDATA%\Dial`).
Depois de salvar, clique em **Aplicar configurações editadas**.

- `Service`: `"YouTubeMusic"`, `"Spotify"`, `"Deezer"`, `"SoundCloud"` ou `"AppleMusic"`.
- `Keys`: atalhos de cada comando, por exemplo `"Ctrl+Shift+F9"` ou `"NumPad7"`.
- `ControllerMode`: `"XInput"` (padrão), `"Steam"` ou `"Off"`.
- `ControllerModifier`: o botão que se segura no controle: `"Back"`, `"Start"`, `"LB+RB"`, `"LThumb"` ou `"RThumb"`.
- `OverlayPosition`: onde aparece o aviso de música nova: `"TopCenter"`, `"TopLeft"`, `"TopRight"` ou `"BottomCenter"`.
- `CardSeconds`: quanto tempo esse aviso fica na tela.
- `ExtraPlaylists` (só YouTube Music): playlists fixas no começo da rádio, inclusive de outras pessoas:
  `[{ "Name": "Pra correr", "Url": "https://music.youtube.com/playlist?list=PL..." }]`

Quem usava o Crew Radio não perde nada: na primeira abertura a pasta `%APPDATA%\CrewRadio` é levada para
`%APPDATA%\Dial`, com login e playlists, e o serviço fica como YouTube Music.

## Problemas conhecidos

- Sem plano pago, os anúncios tocam normalmente. O aviso de música nova ignora os anúncios.
- Se uma playlist não começa, quase sempre a conta saiu do player. Abra o player pelo ícone ♪ e entre de novo.
- Deezer e SoundCloud dependem da página de cada site; se um deles mudar o layout, algum botão pode parar de responder até a próxima versão.
- O log fica em `%APPDATA%\Dial\log.txt`.

## Compilando

Precisa do [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
dotnet publish -c Release -o dist
```

Sai um único `dist\Dial.exe`, já com o .NET dentro.

## Como funciona, por cima

- `IMusicSource` é o que o resto do app enxerga: tocar, pular, volume, playlists e o estado do player.
- `PlayerWindow` hospeda YouTube Music, Deezer ou SoundCloud num WebView2. A janela fica fora da tela em vez
  de escondida, porque o Chromium congela páginas ocultas e a música parava na troca de faixa.
- `Bridges/*.js` são injetados na página de cada serviço e falam com o app pelo mesmo protocolo.
- `SystemMediaSource` controla Spotify e Apple Music pelos controles de mídia do Windows
  (`GlobalSystemMediaTransportControlsSessionManager`) e mexe no volume do app no mixer (NAudio).
- `SpotifyApi` lista as playlists e manda o app tocar uma delas (Web API, login PKCE).
- `OverlayWindow` é uma janela transparente, sempre no topo e que deixa o clique passar. É nela que a faixa
  de capas e o aviso de música nova são desenhados (WPF puro).
- `HotkeyManager` e `ControllerPoller` cuidam do teclado (RegisterHotKey) e do controle (XInput).
- `LoginKeeper` guarda uma cópia criptografada (DPAPI) dos cookies do Google, porque às vezes a sessão cai
  quando o Windows desliga com o programa aberto.

## Licença

MIT. YouTube Music, Spotify, Deezer, SoundCloud, Apple Music e os jogos citados são marcas dos seus donos;
este projeto não tem ligação com nenhum deles.
