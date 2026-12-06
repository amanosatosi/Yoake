# Japanese singing integration fixture

`singing.wav` contains three short human-sung excerpts from the GTSinger corpus,
created by Yu Zhang and the GTSinger contributors. The source is the JA-Soprano-1
control-group recording of 「心做し」, with three takes used for their annotated
nasal, geminate, palatalized and sustained sounds.

- [GTSinger paper and project](https://github.com/AaronZ345/GTSinger)
- [Source dataset and pinned revision](https://huggingface.co/datasets/GTSinger/GTSinger/tree/4426c862beed558b7e1cb8a4dce7e8c0c83bb208/Japanese/JA-Soprano-1/Breathy)
- [Upstream dataset terms](https://github.com/AaronZ345/GTSinger/blob/main/dataset_license.md)
- [CC BY-NC-SA 4.0](https://creativecommons.org/licenses/by-nc-sa/4.0/) applies to this fixture audio and the adapted source annotations.

From the song directory's `Control_Group`, retain 7.880–8.856 s of `0000.wav`,
3.602–5.092 s of `0005.wav` and 9.315–9.665 s of `0007.wav`, in that order.
Convert to mono 16 kHz PCM16 and append 300, 300 and 100 ms of silence,
respectively. The fixture is 3.516 s. SHA-256
`183171e9eadf4c37624995f836fa3e1f0240a3c0f9128685210a646c9e504166`.

`reference-morae.tsv` groups the source phone intervals in the corresponding
`.json` annotations. The reference boundary within a sustained /oː/ is the
midpoint of that vowel and is illustrative. `lyrics.txt` transcribes the short
excerpts with Mangetsu furigana, an explicit long-vowel mark and an ASS override.
These test assets live outside the editor package.
