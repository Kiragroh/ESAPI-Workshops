# Contributing

Thank you for sharing. Questions, ideas, bug reports and your own scripts are all welcome. You may write in English or German.

## Questions and ideas

- **Discussions** are for open questions, sharing experience and ideas.
- **Issues** are for a concrete bug in a script, or for a clearly scoped question about one file.

Please name your Eclipse version, for example 16.1, 17 or 18. Also say whether the script runs as a single-file plug-in, a binary plug-in or a standalone executable.

## Your own scripts and material

### With Git (pull request)

1. Fork the repository.
2. Create a folder `community-contributions/<short-name>/`. Use [community-contributions/_template](community-contributions/_template/README.md) as a starting point.
3. Put at least a `README.md` and your files into it.
4. Open a pull request. The checklist in the pull request helps with the review.

### Without Git

Open a [contribution issue](https://github.com/Kiragroh/ESAPI-Workshops/issues/new?template=contribution.yml) and attach your files as a ZIP. We will put them into `community-contributions/` and name you as the author.

### What a contribution should contain

- A short README: What does the script do, for which Eclipse version, does it read or write, how do you start it?
- Source code instead of a ready-made DLL or EXE. We do not accept compiled files.
- For write-enabled scripts: a preview before the change, new objects with a recognizable prefix (e.g. `z`), no automatic saving.

### What must never be in it

- **Patient data of any kind:** names, IDs, dates of birth, images that identify a patient, DICOM files of real patients, screenshots with a patient header. Invented or anonymized test data are fine if they are marked as such.
- **Credentials:** passwords, API keys, tokens, client secrets. Use example files such as `config.example.env`.
- **Internal infrastructure:** server and computer names, internal IP addresses, network share paths, AE titles of your clinic. Use placeholders such as `192.0.2.10` or `<SERVER>`.
- Code you have no rights to, or Varian files such as DLLs and help files.

## License of contributions

By contributing you agree that your contribution is published under the [MIT license](LICENSE), unless your README names another open-source license. You remain the author. Check beforehand whether you may share the code, for example with your employer.

## How we treat each other

Friendly, factual, helpful. Beginners meet experts here. Every honest question is welcome.

## Clinical note

Nothing in this repository is clinically released. Whoever uses a script clinically takes on its testing and release under the rules of their own clinic.
