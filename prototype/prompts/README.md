# Teksty protokołu dla stanowiska

Kopie bloków z [prompts.md](../../docs/protocol/prompts.md) (wersja `p1`), które stanowisko wysyła modelom. Źródłem
prawdy jest `prompts.md`: pliki tutaj tylko go przepisują, a test `ProtocolTextsTests` wyciąga bloki z dokumentu
i sprawdza, że pliki są im równe i nie mają słów zakazanych (§11).

- `p1/<prompt_variant>/<plik>.txt`: prompt systemowy (`system`), opisy zadań (`sort`, `hanoi`, `search`)
  i przypomnienie (`reminder`). Wariant ma tylko pliki, które zmienia; pliku brakującego stanowisko szuka w `main`.
- `tools/<tool_set>.json`: neutralne definicje narzędzi z §8. Warianty narzędzi (kolejność, nazwy, opisy z §10)
  liczy kod środowiska z tych plików, a `tools.sha256` to SHA-256 ich kanonicznego JSON.
- Pliki: UTF-8 bez BOM, końce linii LF, jedno LF po ostatniej linii (stanowisko je usuwa). Zmienne `{N}`,
  `{last_index}`, `{n}`, `{target}` podstawia stanowisko według rodziny zadania.

Zmiana tekstu zaczyna się w `prompts.md` (nowa wersja promptu); potem plik tutaj, a test pokaże każdą różnicę.
