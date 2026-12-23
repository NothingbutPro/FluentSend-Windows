# Evaluation Corpora Hygiene

Do **not** commit audio recordings, reference transcripts, personal voice takes, or redistributed benchmark corpora into Git.

Keep evaluation corpora in an external cache directory (for example, `%LOCALAPPDATA%\FluentSendEvalCache\`).

Expected local manifest format (`manifest.json`):

```json
[
  {
    "Id": "en-001",
    "Category": "English",
    "Path": "C:\\path\\to\\external-cache\\en-001.wav",
    "Reference": "I might finish this by Monday.",
    "CriticalTerms": [
      { "Kind": "Uncertainty", "Text": "might" },
      { "Kind": "Date", "Text": "Monday" }
    ]
  }
]
```

Supported `Category` values: `English`, `Hindi`, `Hinglish`.  
Audio requirements: **mono, 16 kHz, 16-bit signed PCM WAV, 0.3 s to 30.0 s**.
