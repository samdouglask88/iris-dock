# Íris Dock

Dock flutuante para Windows. A versão nativa usa C# e WPF. A demo em HTML, CSS e JavaScript mostra o protótipo que deu origem ao projeto.

![Ícones do dock se ampliando à medida que o cursor passa](iris-dock.gif)

## Dock nativo

Passe o mouse pelos ícones para ampliar o item em foco e deslocar os vizinhos. Clique para abrir ou restaurar o Explorador, o navegador, o Bloco de Notas ou a Calculadora. Quando houver várias janelas do mesmo app, o dock abre um menu para escolher qual trazer para frente.

O botão **Janelas** lista as outras janelas abertas e traz a opção **Fechar Íris Dock**. Um traço indica o app ativo, e os pontos indicam os outros apps abertos. O dock aparece acima da barra de tarefas no monitor principal e respeita a preferência de animações do Windows.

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
