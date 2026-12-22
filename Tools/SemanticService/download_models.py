#!/usr/bin/env python3
"""Download the two optional local models into <project>/Models.

Set HF_ENDPOINT to a reachable Hugging Face-compatible mirror if needed.
No token is required for these public models.
"""
from pathlib import Path
from huggingface_hub import snapshot_download

ROOT = Path(__file__).resolve().parent.parent.parent
MODELS = ROOT / "Models"
MODELS.mkdir(exist_ok=True)

jobs = {
    "openai/clip-vit-base-patch16": [
        "config.json", "preprocessor_config.json", "pytorch_model.bin", "tokenizer.json",
        "tokenizer_config.json", "vocab.json", "merges.txt", "special_tokens_map.json", "README.md",
    ],
    "Qwen/Qwen2.5-0.5B-Instruct": [
        "config.json", "generation_config.json", "model.safetensors", "tokenizer.json",
        "tokenizer_config.json", "vocab.json", "merges.txt", "LICENSE", "README.md",
    ],
}
for repo, patterns in jobs.items():
    destination = MODELS / repo.split("/")[-1]
    print(f"Downloading {repo} -> {destination}")
    snapshot_download(repo_id=repo, local_dir=str(destination), allow_patterns=patterns)
    print(f"Done: {destination}")
