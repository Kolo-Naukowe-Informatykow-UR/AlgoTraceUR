# experiments

Zapisane konfiguracje eksperymentów w formacie z `schemas/`. Każdy przebieg ma dać się powtórzyć jednym poleceniem
z konfiguracji z tego folderu.

Planowany podział (podfoldery powstają razem z pierwszą konfiguracją):

- `pilot/`: pilotaż według [design.md](../docs/protocol/design.md) §6, do sprawdzenia całego łańcucha i kosztu;
- `study/`: pełne badanie według protokołu z `docs/protocol/`.

Konfiguracja nigdy nie zawiera klucza API, tylko nazwę zmiennej środowiskowej. Konfiguracji użytej w badaniu się nie
zmienia: nowa wersja to nowy plik. Plany prototypu środowiska (`prototype/plans/`) nie są konfiguracjami badania i
nie trafiają tutaj.

Jak seria czyta konfigurację, planuje i wznawia przebiegi: [docs/specs/runner.md](../docs/specs/runner.md); format: [schemas/README.md](../schemas/README.md).
