# Correções e validação da versão 0.2.1

## Busca

A busca aceita variáveis e caminhos existentes, incluindo %appdata%, caminhos completos, shell: e ms-settings:. Os arquivos são consultados no índice do Windows com debounce e proteção contra resultados de consultas anteriores. Sempre há uma ação para abrir a pesquisa nativa. O índice não cobre necessariamente todos os discos e pastas. Consultas fora do índice continuam pelo Explorador.

## Navegadores

As ações Nova janela e Nova janela privativa aparecem também para navegadores abertos sem atalho fixado. Os argumentos são definidos explicitamente para Chrome, Edge, Opera, Firefox, Brave e Vivaldi. Cada janela tem uma única linha com ícone e submenu de ações. A privacidade oferecida corresponde ao modo privativo do navegador, não a um perfil separado permanente.

## Áudio

Aplicativos agrupados pelo executável, ordenados por nome e com ícones reais quando disponíveis. Sons do sistema ficam ao final. Dropdowns começam recolhidos e preservam seu estado durante atualizações. As sessões continuam independentes dentro de cada grupo. A rolagem interna do mixer foi removida para evitar barras sobrepostas.

## Tela cheia

O dock e a barra superior usam a aplicação mais à frente em cada monitor como referência quando o foco está em outra tela ou em um popup. Eventos de foco e geometria antecipam a atualização de visibilidade. O dock não é mostrado inicialmente sobre um aplicativo já em tela cheia.

## Testes executados

23 testes aprovados. Foram acrescentados casos para expansão de %appdata%, endereços shell e configurações, URI de pesquisa, argumentos das janelas de navegador, agrupamento e ordenação de áudio e resultados reais da indexação. O fluxo WPF verifica as opções do navegador não fixado, pesquisa por caminho, dropdowns recolhidos e janelas de tela cheia simuladas com foco transitório. Os testes de integração de busca exigem Windows Search e atalhos indexados no ambiente.

As capturas da interface ficam em TestResults na pasta de saída do projeto de testes. Os testes WPF usam chamadas dentro do processo e não cobrem todas as interações físicas do mouse. Não foi reproduzida uma sessão prolongada do Prime Video real. A mudança de tela cheia foi validada com janelas de teste reais sem bordas, incluindo mais de um monitor quando disponível.
