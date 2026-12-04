# Testing ESAPI scripts

## Ladder (each step is a separate claim)

1. **Compiles** with the target language level – says nothing about behaviour.
2. **UI test offline** – render the view with invented data (no ESAPI), check layout and texts.
3. **Self-test headless on a test patient** – the core runs against real ESAPI objects; report without identifiers.
4. **Window run with a human** on the test patient – the human clicks, decides saving; screenshots only of the script window, check them for identifiers before sharing.
5. **Fresh read-only session** – for writing scripts, a new session reads back what was saved (e.g. the self-test looks for the created `z…` objects). Only this proves the save arrived.
6. **Clinical validation** – your clinic's process, not part of development.

## Test data

- A **test patient of your own clinic** on a test or research system (anonymised or synthetic). Not a real patient, not "just this once".
- Write down what the test case must contain; scripts should report missing parts as findings.

## Optional: automated launching

If your site has a way to start scripts automatically inside Eclipse (a script runner, a test harness, a launcher that can choose the entry class), use it for the self-test step:

- run only read-only self-tests unattended; anything that writes needs a human at the screen;
- one request at a time per user session; never delete other people's pending work;
- keep results (exit code + report file) as evidence; exit code 0 is not "correct".

Without such a tool, start the self-test class manually from a binary plug-in wrapper or use the script's window – the ladder stays the same.
