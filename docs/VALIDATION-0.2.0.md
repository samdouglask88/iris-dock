# Validação do Íris Dock 0.2.0

## Implementado

- Recuperação respeita o encerramento manual e usa o executável sem console.
- Dock e barra superior recolhem no monitor com aplicativo em tela cheia.
- Instalador UTF-8 com BOM compatível com Windows PowerShell 5.1, backup e verificação de hash.
- Mixer de sessões em todas as saídas ativas, com volume, silenciamento e restauração por sessão. Sessões de um mesmo app são exibidas individualmente, evitando alterar inadvertidamente outra sessão.
- Volume e silenciamento do microfone padrão de comunicações.
- Saídas recolhidas inicialmente, atualização de dispositivos e limites de rolagem.
- Menus com estilo consistente, comandos por janela, movimento entre monitores, localização e propriedades quando o executável existe.
- Acesso ao Gerenciador de Tarefas e ao mixer. Configurações globais no seletor de janelas.
- Fixar/desafixar na lista de aplicativos, títulos amigáveis de janelas e animação dos ícones.
- Tratamento de falha do comando de energia.

## Evidência executada

`dotnet test tests/Iris.Dock.Tests -c Release` aprovou 11 casos, sendo 6 unitários, 4 de integração e 1 fluxo integrado da interface WPF.

O teste de isolamento criou duas sessões próprias do host de teste, ajustou volume e mute de uma e conferiu que a segunda e o volume geral permaneceram iguais. O valor original foi restaurado após o teste. Nenhuma gravação ou reprodução sonora foi necessária.

O teste da interface abre janelas temporárias e exercita recolhimento/restauração do dock, pesquisa sem resultados, pesquisa sem distinção de maiúsculas, execução de uma ação de aplicativo, construção dos menus e abertura do áudio. As capturas ficam na pasta TestResults do binário de testes. Esse fluxo utiliza chamadas e eventos WPF dentro do processo. Não equivale a uma suíte externa completa por mouse e teclado com FlaUI.

A publicação self-contained foi concluída sem avisos. O pacote foi instalado pelo Windows PowerShell 5.1. O hash do executável instalado corresponde ao pacote, o arquivo de preferências permaneceu idêntico e o processo principal respondeu. A execução de --ensure-running preservou a janela em primeiro plano e o PID principal.

## Limites e cobertura restante

Ainda exigem reprodução em equipamento real os jogos em tela cheia exclusiva, jogos sem bordas, suspensão/retomada, reinicialização do Explorer, escalas mistas, desconexão física de dispositivos e sessões de várias horas. Não foram executados desligamento ou reinicialização reais. A ausência de falhas nos casos executados não garante ausência de bugs.

O mixer usa NAudio.Wasapi 2.2.1 sob MIT. A licença acompanha a distribuição. O workflow Windows executa os testes unitários. Os testes de integração e interface precisam de uma sessão interativa Windows com áudio e monitores. O workflow remoto ainda não foi executado.

O pacote não inclui um instalador gráfico .exe. A instalação continua pelo script PowerShell incluído no ZIP.
