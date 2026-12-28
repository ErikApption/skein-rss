"""Downloads the tagging models from Hugging Face and writes the files the app needs.

    pip install torch transformers onnx onnxscript onnxruntime sentencepiece protobuf
    python tools/export_tagger_model.py [--model agnews|nli|ner|all] [--out SkeinRss/models]

Each model goes to its own folder under the output directory (default SkeinRss/models):

  ag-news/      textattack/distilbert-base-uncased-ag-news, stage 1: a coarse class
                model.onnx (8 bit, about 65 MB), vocab.txt. Classes: World, Sports, Business, Sci/Tech.
  deberta-nli/  MoritzLaurer/DeBERTa-v3-base-mnli-fever-anli, stage 2: zero-shot topics
                model.onnx (8 bit embeddings, about 445 MB; --small: about 245 MB), spm.model, labels.json
  ner/          dslim/bert-base-NER, places
                model.onnx (8 bit, about 110 MB), vocab.txt (cased), labels.json (BIO labels)

Add --fp32 to keep the weights unquantized (bigger files, exact scores), --small for a smaller, less exact topic model.
"""
import argparse
import json
import pickle
import shutil
import types
from pathlib import Path

import torch
from huggingface_hub import hf_hub_download
from onnxruntime.quantization import QuantType, quantize_dynamic
from transformers import AutoConfig, AutoModelForSequenceClassification, AutoModelForTokenClassification

AGNEWS_REPO = "textattack/distilbert-base-uncased-ag-news"
NLI_REPO = "MoritzLaurer/DeBERTa-v3-base-mnli-fever-anli"
NER_REPO = "dslim/bert-base-NER"
OPSET = 17


# The AG News checkpoint is a pickle from 2020 (before PyTorch 1.6), which PyTorch refuses to load with its safe
# default. A pickle can run code, so it is loaded through an unpickler that only resolves the names a plain state dict
# needs. The other two models ship safetensors and load normally.
_ALLOWED = {
    ("collections", "OrderedDict"),
    ("torch._utils", "_rebuild_tensor_v2"),
    ("torch._utils", "_rebuild_parameter"),
    ("torch", "FloatStorage"),
    ("torch", "LongStorage"),
}


class _StateDictUnpickler(pickle.Unpickler):
    def find_class(self, module, name):
        if (module, name) not in _ALLOWED:
            raise pickle.UnpicklingError(f"Blocked {module}.{name} in the checkpoint")
        return super().find_class(module, name)


_SAFE_PICKLE = types.SimpleNamespace(
    Unpickler=_StateDictUnpickler,
    load=lambda f, **kw: _StateDictUnpickler(f, **kw).load(),
    __name__="safe_pickle",
)


def load_agnews():
    config = AutoConfig.from_pretrained(AGNEWS_REPO)
    model = AutoModelForSequenceClassification.from_config(config)
    weights = hf_hub_download(AGNEWS_REPO, "pytorch_model.bin")
    state = torch.load(weights, map_location="cpu", weights_only=False, pickle_module=_SAFE_PICKLE)
    print(model.load_state_dict(state, strict=False))
    return model.eval()


def export_onnx(model, out: Path, quantize: bool, with_mask: bool = True, **quant) -> None:
    out.mkdir(parents=True, exist_ok=True)
    ids = torch.ones(2, 16, dtype=torch.long)
    mask = torch.ones(2, 16, dtype=torch.long)
    full = out / "model.fp32.onnx"
    torch.onnx.export(
        model,
        (ids, mask),
        str(full),
        input_names=["input_ids", "attention_mask"],
        output_names=["logits"],
        dynamic_axes={
            "input_ids": {0: "batch", 1: "sequence"},
            "attention_mask": {0: "batch", 1: "sequence"},
            "logits": {0: "batch", 1: "sequence"} if not with_mask else {0: "batch"},
        },
        opset_version=OPSET,
        dynamo=False,
    )
    target = out / "model.onnx"
    if quantize:
        quantize_dynamic(str(full), str(target), weight_type=QuantType.QInt8, **quant)
        full.unlink()
    else:
        full.replace(target)


def export_agnews(root: Path, quantize: bool) -> None:
    out = root / "ag-news"
    export_onnx(load_agnews(), out, quantize)
    shutil.copyfile(hf_hub_download(AGNEWS_REPO, "vocab.txt"), out / "vocab.txt")


def export_nli(root: Path, quantize: bool, small: bool = False) -> None:
    out = root / "deberta-nli"
    model = AutoModelForSequenceClassification.from_pretrained(NLI_REPO, dtype=torch.float32).eval()
    # The default 8 bit quantization ruins this model: every input scores about the same. Two settings that work,
    # measured on 72 article and topic pairs against the fp32 model (738 MB):
    #   default  8 bit embedding table only, per channel: 443 MB, scores within 0.02, the same topics pass 0.7.
    #   --small  8 bit matrix products too, per channel: 244 MB, twice as fast, scores off by 0.05 on average and
    #            some fitting topics fall below 0.7.
    ops = ["MatMul", "Gather"] if small else ["Gather"]
    export_onnx(model, out, quantize, op_types_to_quantize=ops, per_channel=True)
    shutil.copyfile(hf_hub_download(NLI_REPO, "spm.model"), out / "spm.model")
    labels = [model.config.id2label[i].lower() for i in range(len(model.config.id2label))]
    (out / "labels.json").write_text(json.dumps(labels), encoding="utf-8")


def export_ner(root: Path, quantize: bool) -> None:
    out = root / "ner"
    model = AutoModelForTokenClassification.from_pretrained(NER_REPO, dtype=torch.float32).eval()
    # Logits are per token, so the output keeps the sequence axis.
    export_onnx(model, out, quantize, with_mask=False)
    shutil.copyfile(hf_hub_download(NER_REPO, "vocab.txt"), out / "vocab.txt")
    labels = [model.config.id2label[i] for i in range(len(model.config.id2label))]
    (out / "labels.json").write_text(json.dumps(labels), encoding="utf-8")


EXPORTS = {"agnews": export_agnews, "nli": export_nli, "ner": export_ner}


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--model", choices=[*EXPORTS, "all"], default="all")
    parser.add_argument("--out", type=Path, default=Path(__file__).resolve().parent.parent / "SkeinRss" / "models")
    parser.add_argument("--fp32", action="store_true", help="do not quantize to 8 bit")
    parser.add_argument("--small", action="store_true", help="smaller, faster, less exact topic model (244 MB instead of 443 MB)")
    args = parser.parse_args()

    names = list(EXPORTS) if args.model == "all" else [args.model]
    for name in names:
        if name == "nli":
            export_nli(args.out, quantize=not args.fp32, small=args.small)
        else:
            EXPORTS[name](args.out, quantize=not args.fp32)
        print(f"Wrote {name} to {args.out}")


if __name__ == "__main__":
    main()