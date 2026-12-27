"""Downloads textattack/distilbert-base-uncased-ag-news from Hugging Face and writes the files the app needs.

    pip install torch transformers onnx onnxscript onnxruntime
    python tools/export_tagger_model.py [output-dir]

The default output directory is SkeinRss/models/ag-news. It gets:
  model.onnx   the classifier, dynamically quantized to 8 bit (about 65 MB instead of 255 MB)
  vocab.txt    the WordPiece vocabulary the app tokenizes with

The model has four classes, in the order of the AG News dataset: World, Sports, Business, Sci/Tech.
"""
import pickle
import shutil
import sys
import types
from pathlib import Path

import torch
from huggingface_hub import hf_hub_download
from onnxruntime.quantization import QuantType, quantize_dynamic
from transformers import AutoConfig, AutoModelForSequenceClassification

REPO = "textattack/distilbert-base-uncased-ag-news"
OPSET = 17


# The checkpoint is a pickle from 2020 (before PyTorch 1.6), which PyTorch refuses to load with its safe default.
# A pickle can run code, so it is loaded through an unpickler that only resolves the names a plain state dict needs.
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


def load_model():
    config = AutoConfig.from_pretrained(REPO)
    model = AutoModelForSequenceClassification.from_config(config)
    weights = hf_hub_download(REPO, "pytorch_model.bin")
    state = torch.load(weights, map_location="cpu", weights_only=False, pickle_module=_SAFE_PICKLE)
    model.load_state_dict(state, strict=False)
    return model.eval()


def main() -> None:
    out = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).resolve().parent.parent / "SkeinRss" / "models" / "ag-news"
    out.mkdir(parents=True, exist_ok=True)

    model = load_model()
    ids = torch.ones(1, 16, dtype=torch.long)
    mask = torch.ones(1, 16, dtype=torch.long)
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
            "logits": {0: "batch"},
        },
        opset_version=OPSET,
        dynamo=False,
    )
    quantize_dynamic(str(full), str(out / "model.onnx"), weight_type=QuantType.QInt8)
    full.unlink()
    shutil.copyfile(hf_hub_download(REPO, "vocab.txt"), out / "vocab.txt")
    print(f"Wrote {out}")


if __name__ == "__main__":
    main()
