"""Makes the golden files the tests compare the .NET tokenizers and models against.

    python tools/make_golden_files.py

Needs the same packages as export_tagger_model.py. Writes SkeinRss.Tests/TestData/golden.json with, from the
Python (Hugging Face) tokenizers and the original PyTorch models: token ids, logits, and the largest difference
between those logits and the exported ONNX models in SkeinRss/models.
"""
import json
from pathlib import Path

import numpy as np
import onnxruntime as ort
import torch
from transformers import AutoModelForSequenceClassification, AutoModelForTokenClassification, AutoTokenizer

ROOT = Path(__file__).resolve().parent.parent
MODELS = ROOT / "SkeinRss" / "models"

NLI_PAIRS = [
    ("Manchester United beat Chelsea 2-1 in the Premier League. A late goal decided the match.", "This text is about football."),
    ("Manchester United beat Chelsea 2-1 in the Premier League. A late goal decided the match.", "This text is about finance."),
    ("The Fed raised interest rates again as inflation stayed high and stocks fell.", "This text is about the economy."),
    ("New Linux kernel released with improved GPU drivers.", "This text is about software."),
    ("Short.", "This text is about AI."),
]
NER_TEXTS = [
    "Protests erupted in Paris and Berlin as the U.S. embassy in New York closed.",
    "Apple CEO Tim Cook visited Beijing, China on Tuesday.",
    "Floods hit Rio de Janeiro; the United Nations sent aid to Brazil.",
]


def onnx_logits(path, feeds):
    session = ort.InferenceSession(str(path))
    return session.run(None, feeds)[0]


def nli():
    repo = "MoritzLaurer/DeBERTa-v3-base-mnli-fever-anli"
    tok = AutoTokenizer.from_pretrained(repo)
    model = AutoModelForSequenceClassification.from_pretrained(repo, dtype=torch.float32).eval()
    out = []
    for text, hypothesis in NLI_PAIRS:
        enc = tok(text, hypothesis, return_tensors="pt")
        with torch.no_grad():
            torch_logits = model(**enc).logits.numpy()
        feeds = {"input_ids": enc["input_ids"].numpy(), "attention_mask": enc["attention_mask"].numpy()}
        onnx = onnx_logits(MODELS / "deberta-nli" / "model.onnx", feeds)
        out.append({
            "text": text, "hypothesis": hypothesis,
            "ids": enc["input_ids"][0].tolist(),
            "logits": torch_logits[0].tolist(),
            "onnx_logits": onnx[0].tolist(),
        })
    # One padded batch, as the app sends it.
    encs = tok([p[0] for p in NLI_PAIRS], [p[1] for p in NLI_PAIRS], return_tensors="pt", padding=True)
    with torch.no_grad():
        batch_torch = model(**encs).logits.numpy()
    batch_onnx = onnx_logits(MODELS / "deberta-nli" / "model.onnx",
                             {"input_ids": encs["input_ids"].numpy(), "attention_mask": encs["attention_mask"].numpy()})
    return {"pairs": out, "batch_max_diff": float(np.abs(batch_torch - batch_onnx).max()),
            "pad_id": tok.pad_token_id, "cls_id": tok.cls_token_id, "sep_id": tok.sep_token_id,
            "id2label": model.config.id2label}


def ner():
    repo = "dslim/bert-base-NER"
    tok = AutoTokenizer.from_pretrained(repo)
    model = AutoModelForTokenClassification.from_pretrained(repo, dtype=torch.float32).eval()
    out = []
    for text in NER_TEXTS:
        enc = tok(text, return_tensors="pt", return_offsets_mapping=True)
        offsets = enc.pop("offset_mapping")[0].tolist()
        with torch.no_grad():
            torch_logits = model(**enc).logits.numpy()
        feeds = {"input_ids": enc["input_ids"].numpy(), "attention_mask": enc["attention_mask"].numpy()}
        onnx = onnx_logits(MODELS / "ner" / "model.onnx", feeds)
        out.append({
            "text": text, "ids": enc["input_ids"][0].tolist(), "offsets": offsets,
            "tokens": tok.convert_ids_to_tokens(enc["input_ids"][0]),
            "labels": [model.config.id2label[i] for i in torch_logits[0].argmax(-1).tolist()],
            "onnx_labels": [model.config.id2label[i] for i in onnx[0].argmax(-1).tolist()],
            "logits": torch_logits[0].tolist(),
        })
    return out


if __name__ == "__main__":
    target = ROOT / "SkeinRss.Tests" / "TestData"
    target.mkdir(parents=True, exist_ok=True)
    golden = {"nli": nli(), "ner": ner()}
    (target / "golden.json").write_text(json.dumps(golden, indent=1), encoding="utf-8")
    print("nli batch max diff", golden["nli"]["batch_max_diff"])
    for p in golden["nli"]["pairs"]:
        print(np.round(p["logits"], 2), np.round(p["onnx_logits"], 2), p["hypothesis"])
    for n in golden["ner"]:
        print(n["labels"] == n["onnx_labels"], [t for t, l in zip(n["tokens"], n["labels"]) if l != "O"])