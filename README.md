# Íris Dock

Dock flutuante para Windows. A versão nativa usa C# e WPF. A demo em HTML, CSS e JavaScript mostra o protótipo que deu origem ao projeto.

![Ícones do dock se ampliando à medida que o cursor passa](iris-dock.gif)

## Dock nativo

Passe o mouse pelos ícones para ampliar o item em foco e deslocar os vizinhos. O dock usa ícones do Windows e acrescenta os apps com janelas abertas ao lado dos atalhos fixos do Explorador, do navegador, do Bloco de Notas e da Calculadora.

Clique no ícone do app ativo para minimizar a janela. Clique de novo para restaurá-la. Quando o Windows disponibiliza a miniatura, o Íris anima a imagem da janela real entre o desktop e o ícone. O efeito também reage aos eventos de minimizar e restaurar do Windows e respeita a preferência de animações do sistema. Quando houver várias janelas do mesmo app, o dock oferece um menu para escolher qual trazer para frente.

Um traço indica o app ativo, e os pontos indicam os outros apps abertos. O Íris abre um dock transparente e sem moldura em cada monitor, com os atalhos fixos e os apps com janelas naquela tela. Cada dock se ajusta à escala do monitor e reserva sua própria faixa para as janelas maximizadas quando a barra original está recolhida.

Clique com o botão direito em um app para **Fixar no dock** ou **Desafixar do dock**. Arraste os ícones para mudar de posição ou, com um ícone em foco, use **Ctrl + ←** ou **Ctrl + →**. A lista de apps fixados e a ordem são compartilhadas entre os monitores e salvas a cada mudança.

O Íris começa a funcionar assim que abre e fica na área de notificação. Nas configurações, **Dock** ajusta tamanho, espaçamento e ampliação dos ícones. **Painel** controla o vidro, a intensidade da tinta e o arredondamento. As duas seções mostram uma prévia conforme você ajusta os valores. **Comportamento** controla a ocultação das barras e as animações das janelas. O botão **Salvar** aplica e guarda a configuração.

O Íris oculta as barras do Windows em todos os monitores enquanto a substituição está ativa. Clique no símbolo do Windows no dock ou pressione **Win** para abrir o painel. Os apps mais usados pelo Íris aparecem primeiro, com a frequência salva no computador. Clique em **Volume** para escolher uma saída de áudio conectada. O brilho é ajustado no monitor em que o painel foi aberto e depende do suporte do monitor ao controle pelo Windows. O Bluetooth só aparece se o Windows detectar um adaptador. Por **Janelas → Restaurar as barras do Windows**, você pode devolver as barras durante a sessão. Fechar o Íris restaura a configuração anterior, inclusive se o processo principal for encerrado abruptamente.

Por padrão, a barra superior aparece na tela principal. Em **Configurações → Barra superior**, escolha as telas e confira o estado da barra em cada uma. Ela mostra a janela em uso, atalhos para busca e janelas, rede, volume, calendário e bateria quando disponível. A barra reserva uma faixa no topo e se recolhe automaticamente no monitor em que um app estiver em tela cheia.

Para executar a partir do código-fonte, use o SDK do .NET 10 no Windows.

```powershell
dotnet run --project src/Iris.Dock/Iris.Dock.csproj
```

## Demo web

Abra [index.html](index.html) em um navegador. A demo funciona localmente com HTML, CSS e JavaScript, sem instalação ou dependências externas.

- Passe o mouse sobre o dock para ampliar o ícone sob o cursor e afastar os vizinhos.
- Troque entre os apps para experimentar as transições. O traço indica o app em uso, e os pontos mostram os que continuam abertos.
- Minimize uma janela e clique no ícone dela para restaurá-la.
- Use as setas para navegar pelo dock quando um ícone estiver em foco. O painel de controles rápidos permite reduzir o movimento.

Os apps e as janelas desta demo são simulados no navegador.

## Licença

O Íris Dock é distribuído sob a [licença MIT](LICENSE).
