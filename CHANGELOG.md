# Changelog

<!--
Add one "## <version>" heading per release, newest first, with one entry per line.
publish.ps1 sends the section matching the version in MSC_Localization_Core.cs to NexusMods.
-->

## 1.2.7

- Atualiza as fontes com acentos e cedilha no menu e no jogo. As duas variantes Dosis do MSC mantêm maiúsculas e minúsculas.
- Evita avisos da Unity ao substituir fontes estáticas em textos que tinham tamanho ou estilo definido para fontes dinâmicas.
- O F8 valida os arquivos e as fontes antes de aplicar as alterações. Se houver erro, mantém o pacote em uso e indica o arquivo e a linha quando disponíveis.
- O F8 reaplica traduções a textos já traduzidos e restaura o texto e a fonte originais quando uma entrada ou um mapeamento é removido.
- Corrige a leitura de valores decimais nos ajustes de posição e tamanho, independentemente do idioma do sistema.
- Corrige quebras de linha, parâmetros de mensagens dinâmicas e traduções de trechos de frases que podiam substituir textos de controles.
- Remove entradas repetidas e dá prioridade a `translate.txt` quando a mesma chave ou o mesmo padrão aparece em `translate_mod.txt`.

## 1.2.6

- Reduz as consultas de áudio das legendas expandidas e mantém o limite de 7 metros para falas em 3D.
- Reduz o processamento das legendas de rádio e TV e mantém a prioridade das conversas próximas.
- Evita reescrever legendas e sombras acima dos personagens enquanto o texto permanece igual.
- Reduz as buscas do PlayMaker no carregamento e reúne a tradução e a aplicação de fontes na mesma passagem ao recarregar com F8.
- Reaproveita traduções repetidas nas lojas de mods e nas placas do GoKart e reduz as buscas por mods instalados.
- Diferencia as imagens de título do Wild Vest e do Fishgame pelas dimensões, inclusive quando o nome do PNG tem um sufixo numérico.
- Remove rotinas e referências sem uso no projeto.

## 1.2.5

- Traduz as falas da loja KartParts, as provocações dos pilotos e os avisos de corrida e oficina do My Summer Go-Cart.
- Localiza as placas de inscrição, os resultados e as tabelas da oficina, preservando preços e estados da corrida.
- Adiciona três artes da KartParts ao pacote separado `GoKart.zip`. Ative a substituição de texturas e a opção “Carregar texturas de mods” para aplicá-las.
- Aplica as artes aos materiais que o GoKart cria após a carga da cena e reaplica as traduções com F8.
