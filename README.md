# Íris Dock

<img src="src/Iris.Dock/Assets/iris-mark.png" alt="Símbolo do Íris" width="56" height="56">

Dock flutuante e barra superior opcional para Windows, feitos em C# e WPF.

[Baixar Íris Dock para Windows x64](https://github.com/samdouglask88/iris-dock/releases/latest/download/IrisDock.exe)

![Comparação do painel nativo aberto sobre fundos vermelho e azul](docs/media/vidro-adaptavel.gif)

## Painel e vidro adaptável

Abra o painel pelo **símbolo do Windows no dock** ou pela **tecla Win** enquanto o Íris substitui a barra do Windows. A cada abertura, o painel desfoca a área atrás dele e aproveita a cor do fundo. O GIF alterna duas capturas reais do painel. [Imagem pelo dock](docs/media/painel-dock.png)

**Buscar**, na barra superior, abre um campo compacto. Ao digitar, você pode filtrar por apps, arquivos ou pastas. Correspondências exatas aparecem primeiro, e **Pesquisar no Explorador** fica disponível como ação separada. Em **Configurações → Comportamento**, você pode escolher um atalho global para abrir essa busca.

O painel reúne busca de aplicativos, apps mais usados e controles do sistema. Clique em **Volume** para trocar a saída de áudio. A disponibilidade do brilho, do Wi-Fi e do Bluetooth depende do hardware reconhecido pelo Windows.
Em **Energia**, use **Bloquear**, **Suspender**, **Reiniciar** ou **Desligar**. O Íris pede confirmação antes de suspender, reiniciar ou desligar.

## Dock nativo

Passe o mouse pelos ícones para ampliar o item em foco e deslocar os vizinhos. O dock usa ícones do Windows e acrescenta os apps com janelas abertas ao lado dos atalhos fixos do Explorador, do navegador, do Bloco de Notas e da Calculadora.

Clique no ícone do app ativo para minimizar a janela. Clique de novo para restaurá-la. Quando o Windows disponibiliza a miniatura, o Íris anima a imagem da janela real entre o desktop e o ícone. O efeito também reage aos eventos de minimizar e restaurar do Windows e respeita a preferência de animações do sistema. Quando houver várias janelas do mesmo app, o dock oferece um menu para escolher qual trazer para frente.

Um traço indica o app ativo, e os pontos indicam os outros apps abertos. O Íris abre um dock transparente e sem moldura em cada monitor, com os atalhos fixos e os apps com janelas naquela tela. Cada dock se ajusta à escala do monitor e reserva sua própria faixa para as janelas maximizadas quando a barra original está recolhida.

Clique com o botão direito em um app para **Fixar no dock** ou **Desafixar do dock**. Arraste os ícones para mudar de posição ou, com um ícone em foco, use **Ctrl + ←** ou **Ctrl + →**. A lista de apps fixados e a ordem são compartilhadas entre os monitores e salvas a cada mudança.

Em **Configurações → Atalhos fixados**, você pode ver a lista completa, mover itens, desafixar e desfazer as mudanças antes de salvar.

Para adicionar um app, arraste um resultado da busca do Íris para o dock. Você também pode arrastar um executável `.exe` ou um atalho `.lnk` do Explorador. Solte o item na posição indicada pela marca entre os ícones.

## Barra superior

Por padrão, a barra fina e transparente aparece na tela principal. Em **Configurações → Barra superior**, escolha as telas e confira o estado da barra em cada uma. Ela mostra a janela em uso e reúne atalhos de busca, janelas, rede, volume, calendário e bateria quando disponível. Os ícones crescem ao passar o mouse. A barra reserva uma faixa no topo e se recolhe quando um app entra em tela cheia naquele monitor.

- **Rede** mostra o estado da conexão e oferece o controle do Wi-Fi quando disponível.
- **Volume** abre o ajuste de volume com a lista de saídas de áudio.
- **Controles** abre os ajustes rápidos de rede, áudio, brilho e Bluetooth, conforme o hardware.

## Configurações

A engrenagem do dock abre os ajustes de tamanho, espaçamento e ampliação dos ícones. A aba **Painel** permite ligar o vidro e ajustar a intensidade da tinta e o arredondamento com prévia. Em **Comportamento**, você controla a substituição da barra do Windows e as animações de janelas.

Em **Comportamento**, ative **Iniciar com o Windows** e salve para abrir o Íris automaticamente ao entrar na sua conta.

![Aba Painel com prévia e ajustes do vidro](docs/media/configuracoes-painel.png)

Enquanto a substituição está ativa, o Íris oculta as barras do Windows em todos os monitores. Use **Janelas → Restaurar as barras do Windows** para trazê-las de volta durante a sessão. Fechar o Íris restaura a configuração anterior, inclusive se o processo principal for encerrado abruptamente.

## Executar

Baixe `IrisDock.exe` na [página de releases](https://github.com/samdouglask88/iris-dock/releases/latest) e abra o arquivo. A versão portátil inclui o runtime .NET.

O pacote também contém `Install-IrisDock.ps1`. Extraia o ZIP e execute o script no PowerShell para instalar ou atualizar o Íris em `%LOCALAPPDATA%\Programs\Íris Dock`. Ele preserva as preferências em `%LOCALAPPDATA%\IrisDock` e espera o dock confirmar que iniciou. Se a atualização falhar, o script restaura o executável anterior.

Na primeira abertura, consulte os [termos de uso](docs/TERMOS.txt), as [licenças do executável](docs/LICENCAS.txt) e o [aviso de privacidade](docs/PRIVACIDADE.txt). O Íris só inicia o dock depois do aceite.

Para executar a partir do código-fonte, use o SDK do .NET 10 no Windows.

```powershell
dotnet run --project src/Iris.Dock/Iris.Dock.csproj
```

Para gerar o executável e o pacote de instalação:

```powershell
./scripts/Package-IrisDock.ps1
```

## Demo web

Abra [index.html](index.html) em um navegador para experimentar o protótipo que deu origem ao Íris. A demo usa HTML, CSS e JavaScript e simula os apps e as janelas.

- Passe o mouse sobre o dock para ampliar o ícone sob o cursor e afastar os vizinhos.
- Troque entre os apps para experimentar as transições. O traço indica o app em uso, e os pontos mostram os que continuam abertos.
- Minimize uma janela e clique no ícone dela para restaurá-la.
- Use as setas para navegar pelo dock quando um ícone estiver em foco. O painel de controles rápidos permite reduzir o movimento.

[GIF do protótipo web](iris-dock.gif)

## Licença

O Íris Dock é distribuído sob a [licença MIT](LICENSE).

## Versão 0.2.0

O painel de áudio apresenta sessões dos aplicativos em todas as saídas ativas, inclusive jogos, com volume e silenciamento independentes. O microfone padrão de comunicações tem seus próprios controles. Os nomes das janelas ajudam a identificar processos como Java. A lista acompanha novas sessões sem reconstruir os controles durante a interação.

Os menus dos aplicativos usam o mesmo estilo do Íris e incluem maximizar, fechar normalmente, mover para outro monitor, localização e propriedades quando disponíveis. O Gerenciador de Tarefas fica acessível nos controles, na pesquisa e nos menus. A lista de aplicativos amplia os ícones respeitando a preferência de animação do Windows.

O dock e a barra superior se recolhem no monitor com uma janela em tela cheia. Fechar o Íris manualmente registra essa intenção e impede a recuperação automática. Abrir o executável manualmente libera a recuperação novamente.

Execute os testes no Windows com `dotnet test tests/Iris.Dock.Tests -c Release`. Os testes de interface abrem janelas temporárias. As categorias Unit, Integration e EndToEnd podem ser selecionadas pelo filtro do dotnet test. Os testes de interface exercitam o fluxo WPF dentro do processo de teste. Jogos reais e alterações de hardware exigem validação adicional no equipamento.

## Correções da versão 0.2.1

A busca abre caminhos e variáveis como `%appdata%`, `shell:startup` e endereços `ms-settings:`. Resultados de arquivos são consultados no índice do Windows, com uma ação explícita para pesquisar no Explorador. Arquivos fora do índice podem exigir busca no Explorador ou configuração da indexação. O Íris não varre todos os discos em segundo plano.

O menu do navegador aberto oferece **Nova janela** e **Nova janela privativa**, inclusive quando o navegador não está fixado. Cada janela tem um único submenu de ações, com seu ícone.

O áudio agrupa sessões por executável em ordem alfabética, com os sons do sistema ao final. Cada aplicativo abre em um dropdown recolhido com seu ícone. Sessões e dispositivos continuam com controles independentes dentro do aplicativo. Há apenas uma rolagem no painel.

A detecção de tela cheia considera a aplicação mais à frente em cada monitor quando o foco passa para outra tela ou para um popup. Mudanças de geometria e de foco também atualizam a visibilidade do dock e da barra superior.
