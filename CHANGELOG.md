# Changelog

<!--
Add one "## <version>" heading per release, newest first, with one entry per line.
publish.ps1 sends the section matching the version in MSC_Localization_Core.cs to NexusMods.
-->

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
