<div align="center">

<img src="src/TeclaMagica/app.ico" width="96" alt="Ícone do Tecla Mágica">

# Tecla Mágica

**Controle a música do PC e do Spotify com qualquer tecla do teclado.**

Aperta uma tecla, a música pausa. Aperta de novo, volta. Funciona com o Spotify, o YouTube, players de vídeo e até com o Spotify tocando no celular.

<br>

<a href="https://github.com/samukamarqss/tecla-magica/releases/latest/download/TeclaMagica.exe">
  <img src="https://img.shields.io/badge/Baixar%20para%20Windows-0067C0?style=for-the-badge&logo=windows11&logoColor=white" alt="Baixar para Windows" height="44">
</a>

<sub>Windows 10 e 11 · 64 bits · grátis e de código aberto</sub>

<br><br>

<img src="docs/screenshots/app.png" width="560" alt="Janela do Tecla Mágica">

</div>

---

## O que ele faz

- **Qualquer tecla vira um botão de mídia.** Escolha quantas teclas quiser, cada uma com sua ação: tocar/pausar, próxima, anterior, mudo, volume.
- **Pausa todo o áudio do PC de uma vez**, e o próximo aperto devolve exatamente o que estava tocando.
- **Spotify em qualquer aparelho.** Conecte sua conta e controle a música até quando ela está tocando no celular (Spotify Connect).
- **Playlist padrão.** Se nada estiver tocando, a tecla já começa sua playlist favorita, inclusive as que o Spotify monta pra você, como a *On Repeat*.
- **Aviso na tela** com a capa e o nome da música, igual ao do volume do Windows.
- **Shift + tecla** abre o app a qualquer momento.
- **Inicia com o Windows** e fica quietinho na bandeja, perto do relógio.
- Visual nativo do Windows 11, com a cor de destaque do seu sistema.

## Como instalar

1. Clique em **[Baixar para Windows](https://github.com/samukamarqss/tecla-magica/releases/latest/download/TeclaMagica.exe)**.
2. Abra o `TeclaMagica.exe`. Não precisa instalar nada.
3. Na seção **Teclas**, clique na tecla da lista e aperte a que você quer usar. Pronto.

> **O Windows avisou "O Windows protegeu o computador"?** Isso aparece com programas novos que ainda não têm assinatura digital paga. Clique em **Mais informações → Executar assim mesmo**. O código está todo aqui no repositório, se quiser conferir.

## Conectar o Spotify (opcional)

Sem conectar, o app já controla qualquer áudio que esteja tocando no PC. Conectar serve pra controlar o Spotify em **outros aparelhos** (celular, caixa de som) e usar a **playlist padrão**. Precisa de **Spotify Premium**, que é uma exigência do próprio Spotify.

O Spotify pede que cada pessoa crie o próprio "app" de acesso. É grátis e leva uns 2 minutos:

1. No Tecla Mágica, clique em **Abrir painel** e entre com sua conta do Spotify.
2. Clique em **Create app** e dê qualquer nome.
3. Em **Redirect URIs**, cole `http://127.0.0.1:8888/callback` (o app tem um botão **Copiar**).
4. Marque **Web API** e salve.
5. Copie o **Client ID**, cole no Tecla Mágica e clique em **Conectar**.

### Usar a On Repeat (ou outra playlist do Spotify) como padrão

Playlists que o Spotify monta pra você não aparecem na lista. Use o link:

1. No Spotify, abra a playlist e vá em **⋯ → Compartilhar → Copiar link da playlist**.
2. No Tecla Mágica, clique em **Playlist padrão → Usar link copiado**.

## Privacidade

- Nada sai do seu computador, a não ser as chamadas para a API oficial do Spotify, se você conectar.
- O login usa o fluxo PKCE do Spotify: o app nunca vê sua senha.
- As configurações ficam em `%AppData%\TeclaMagica\config.json`. Para desconectar, clique em **Desconectar** no app.

## Dúvidas comuns

**A tecla não faz nada com o Spotify tocando no celular.**
Conecte sua conta do Spotify no app. Sem isso o Windows não enxerga a música que toca em outro aparelho.

**"Abre o Spotify em algum aparelho".**
O Spotify precisa estar aberto (mesmo em segundo plano) em algum aparelho para receber o comando.

**Quero que a tecla continue digitando normalmente.**
Desligue **Não digitar o caractere** em Opções.

**Como desinstalar?**
Clique com o botão direito no ícone da bandeja → **Sair**, desligue **Iniciar com o Windows** antes, se quiser, e apague o `.exe`.

## Compilar o código

Precisa do [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/samukamarqss/tecla-magica.git
cd tecla-magica
.\build.ps1
```

O executável sai em `dist\TeclaMagica.exe`.

## Licença

[MIT](LICENSE) © Samuel Marques
