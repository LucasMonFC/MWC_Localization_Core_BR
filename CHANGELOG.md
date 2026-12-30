# Changelog

<!--
Add one "## <version>" heading per release, newest first, with one entry per line.
publish.ps1 sends the section matching the version in MWC_Localization_Core.cs to NexusMods.
-->

## 1.7.3

- Traduzidas as sete descrições que o CardPayments 1.4.3 usa para registrar novos pagamentos no extrato bancário.
- As traduções do SirkkaLegacy e do extrato do CardPayments agora usam o texto original como chave em `translate_mod.txt`. Ao atualizar um pacote personalizado, remova os prefixos `SirkkaLegacy:` e `CardPayments:` das chaves desses mods.
- O pacote brasileiro reaproveita as traduções de “Dinheiro insuficiente” e “Pagamento auto PSK” dos dicionários do jogo.

## 1.7.2

- Restauradas as 16 fontes originais do jogo, com acentos e cedilha nas seis que precisavam desses caracteres.
- Corrigidas traduções de controles que podiam ser substituídas por trechos de frases de outros mods.
- Corrigidas as quebras de linha nas chaves e a seleção de traduções para mensagens dinâmicas de aluguel, peças e máquinas de venda.
- Corrigida a leitura de valores decimais de posição e tamanho das fontes em computadores com diferentes configurações regionais.
- O F8 agora atualiza textos já traduzidos, restaura textos e fontes removidos do pacote e respeita os elementos excluídos.
- O F8 valida os arquivos antes da troca e mantém o pacote ativo quando encontra erros. Os detalhes indicam o arquivo e a linha quando disponíveis.
- Reduzidas as alocações nas consultas aos classificados e nas traduções repetidas.
- Removidas as linhas repetidas nos arquivos de tradução e reorganizadas as regras de aluguel e de peças.
- Quando uma chave ou um padrão se repete entre arquivos, o jogo prioriza `translate.txt`, seguido por `translate_msc.txt` e `translate_mod.txt`.

## 1.7.1

- Adicionadas 16 traduções para o mod SirkkaLegacy 0.4.9, incluindo a carta da avó, o testamento, a conta de luz e os avisos de pagamento.
- Traduzidos o nome da barra estabilizadora dianteira e suas abreviações nos classificados, com a medida em milímetros quando disponível.

## 1.7.0

- Reduzidas as consultas de áudio das legendas expandidas, mantendo o alcance de 7 metros para falas em 3D.
- Otimizadas a troca de legendas do rádio e da TV e a atualização de textos e sombras acima dos personagens.
- Reduzidas as buscas de objetos do PlayMaker durante o carregamento e a recarga pelo F8.
- Reduzidas as alocações ao procurar traduções, aplicar fontes e exibir textos repetidos nos mods BillsOnline e ClassifiedsOnline.
- Corrigida a identificação da opção de receber dinheiro na entrega de lenha e com o tio.
- Corrigida a troca indevida das imagens de título entre Wild Vest e Fishgame.
- Removidas regras de outro jogo, rotinas antigas sem uso e referências desnecessárias do projeto.

## 1.6.9

- Adicionadas legendas em português para mais programas e propagandas de TV.
- Corrigida a exibição das legendas do rádio quando o áudio muda durante o jogo.
- Corrigida a sincronização das legendas dos programas e das propagandas da TV, inclusive ao ligar a TV com a transmissão em andamento.
- Ajustados os tempos das legendas de 17 anúncios e vinhetas e 18 clipes de programas de rádio com base nos áudios do jogo.
- Reduzidas as verificações com a TV desligada e as buscas de falas e ações do PlayMaker durante a transmissão.
- Padronizados os asteriscos no começo e no fim das legendas de programas e propagandas.

## 1.6.8
Teste API Nexus
