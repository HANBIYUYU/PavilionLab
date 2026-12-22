#!/usr/bin/env python3
"""Local, optional model sidecar for Pavilion Lab.

CLIP embeds *objects observed by the robot*; Qwen only rewrites a user query into
short English CLIP captions.  Neither model receives scene files, object IDs,
ground-truth labels or robot control.  All weights are loaded from local folders.
"""
from __future__ import annotations

import argparse
import base64
import json
import logging
import re
import threading
import time
import traceback
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

import torch
from PIL import Image
from transformers import AutoModelForCausalLM, AutoTokenizer, CLIPModel, CLIPProcessor

LOG = logging.getLogger("pavilion-semantic")


def _tensor(value: Any) -> torch.Tensor:
    if torch.is_tensor(value):
        return value
    for name in ("pooler_output", "image_embeds", "text_embeds", "last_hidden_state"):
        candidate = getattr(value, name, None)
        if torch.is_tensor(candidate):
            return candidate
    if isinstance(value, (tuple, list)) and value and torch.is_tensor(value[0]):
        return value[0]
    raise TypeError(f"Unexpected model output: {type(value)!r}")


def _unit(matrix: torch.Tensor) -> torch.Tensor:
    return matrix / matrix.norm(dim=-1, keepdim=True).clamp_min(1e-12)


class LocalModels:
    def __init__(self, clip_dir: Path, llm_dir: Path, device: str = "auto") -> None:
        self.device = torch.device(
            device if device != "auto" else ("cuda" if torch.cuda.is_available() else "cpu")
        )
        self.lock = threading.Lock()
        LOG.info("Loading CLIP from %s on %s", clip_dir, self.device)
        self.clip_processor = CLIPProcessor.from_pretrained(str(clip_dir), local_files_only=True)
        self.clip = CLIPModel.from_pretrained(str(clip_dir), local_files_only=True).to(self.device).eval()
        LOG.info("Loading Qwen from %s", llm_dir)
        self.tokenizer = AutoTokenizer.from_pretrained(str(llm_dir), local_files_only=True)
        self.llm = AutoModelForCausalLM.from_pretrained(
            str(llm_dir), local_files_only=True, dtype=torch.float16 if self.device.type == "cuda" else torch.float32
        ).to(self.device).eval()
        self.clip_name = clip_dir.name
        self.llm_name = llm_dir.name
        self.dim = int(self.clip.config.projection_dim)
        self.started = time.time()
        LOG.info("Models ready (embedding dimension %d)", self.dim)
        for name, param in list(self.clip.named_parameters()) + list(self.llm.named_parameters()):
            if param.requires_grad:
                param.requires_grad_(False)

    @torch.inference_mode()
    def embed_image(self, image: Image.Image) -> list[float]:
        inputs = self.clip_processor(images=image, return_tensors="pt")
        pixel_values = inputs["pixel_values"].to(self.device)
        with self.lock:
            features = _tensor(self.clip.get_image_features(pixel_values=pixel_values))
            vector = _unit(features.float())[0].cpu().tolist()
        return vector

    def _rewrite_query(self, text: str) -> dict[str, Any]:
        system = (
            "You rewrite a search phrase for English CLIP image retrieval in an exhibition hall. "
            "Do not answer the request. Translate Chinese to English and preserve concrete visual "
            "attributes such as colour, material or shape. Return ONLY one JSON object in the exact "
            'shape {"terms":["..."],"captions":["..."]}, with no markdown. '
            "terms: 2 to 4 lowercase English noun phrases, each 1 to 3 words, literal object type first. "
            'captions: 1 or 2 short English phrases that start with "a photo of ". '
            "Always keep the literal object named by the user; never replace it with an unrelated object. "
            'Examples: "一把红色的椅子" -> {"terms":["chair","red chair"],"captions":["a photo of a red chair"]}; '
            '"能坐的东西" -> {"terms":["chair","sofa","seat"],"captions":["a photo of a chair or sofa"]}; '
            '"plant" -> {"terms":["plant","potted plant"],"captions":["a photo of a plant"]}; '
            '"exhibition stand" -> {"terms":["exhibition stand","display stand"],"captions":["a photo of an exhibition stand"]}. '
            "Never output single letters. Output only JSON."
        )
        messages = [
            {"role": "system", "content": system},
            {"role": "user", "content": "一把红色的椅子"},
            {"role": "assistant", "content": '{"terms":["chair","red chair"],"captions":["a photo of a red chair","a photo of a chair"]}'},
            {"role": "user", "content": "能坐的东西"},
            {"role": "assistant", "content": '{"terms":["chair","sofa","seat"],"captions":["a photo of a chair or sofa"]}'},
            {"role": "user", "content": "plant"},
            {"role": "assistant", "content": '{"terms":["plant","potted plant"],"captions":["a photo of a plant"]}'},
            {"role": "user", "content": "exhibition stand"},
            {"role": "assistant", "content": '{"terms":["exhibition stand","display stand"],"captions":["a photo of an exhibition stand"]}'},
            {"role": "user", "content": text},
        ]
        prompt = self.tokenizer.apply_chat_template(messages, tokenize=False, add_generation_prompt=True)
        inputs = self.tokenizer([prompt], return_tensors="pt", truncation=True, max_length=1024).to(self.device)
        with self.lock:
            generated = self.llm.generate(
                **inputs,
                max_new_tokens=110,
                do_sample=False,
                pad_token_id=self.tokenizer.eos_token_id,
            )
        output_ids = generated[0][inputs["input_ids"].shape[1]:]
        raw = self.tokenizer.decode(output_ids, skip_special_tokens=True).strip()
        parsed = self._parse_vocabulary(raw)
        return {"raw": raw, "terms": parsed[0], "captions": parsed[1]}

    @staticmethod
    def _parse_vocabulary(raw: str) -> tuple[list[str], list[str]]:
        content = raw.strip()
        content = re.sub(r"^```(?:json)?\s*", "", content, flags=re.I)
        content = re.sub(r"\s*```$", "", content)
        start = content.find("{")
        if start >= 0:
            try:
                value, _ = json.JSONDecoder().raw_decode(content[start:])
                if isinstance(value, dict):
                    raw_terms = value.get("terms", [])
                    raw_captions = value.get("captions", [])
                    terms = [str(v).strip() for v in (raw_terms if isinstance(raw_terms, list) else [raw_terms]) if str(v).strip()]
                    captions = [str(v).strip() for v in (raw_captions if isinstance(raw_captions, list) else [raw_captions]) if str(v).strip()]
                    if terms:
                        return _clean_terms(terms), _clean_captions(captions)
            except (ValueError, TypeError):
                LOG.warning("Could not parse LLM JSON: %s", raw[:500])
        # A deterministic fallback keeps search available even if a future model
        # ignores the JSON instruction.  This fallback does not claim LLM output.
        plain = re.sub(r"[\"'{}[\]]", " ", content)
        chunks = [c.strip(" .:-*0123456789") for c in re.split(r"[,\n;/]+", plain)]
        terms = [c for c in chunks if 1 <= len(c.split()) <= 5 and len(c) <= 48 and ":" not in c]
        return _clean_terms(terms), []

    @torch.inference_mode()
    def query(self, text: str) -> dict[str, Any]:
        started = time.time()
        rewrite_error = None
        try:
            rewritten = self._rewrite_query(text)
        except Exception as error:  # keep raw CLIP fallback available
            LOG.exception("Qwen rewrite failed")
            rewrite_error = str(error)
            rewritten = {"raw": "", "terms": [text.strip()], "captions": []}
        terms = rewritten["terms"]
        captions = rewritten["captions"]
        prompts: list[str] = []
        for term in terms[:6]:
            prompts.append("a photo of a " + term)
        prompts.extend(captions[:3])
        if not prompts:
            prompts = ["a photo of a " + text.strip()]
        prompts = list(dict.fromkeys(prompts))[:9]
        inputs = self.clip_processor(text=prompts, return_tensors="pt", padding=True, truncation=True, max_length=77)
        inputs = {key: value.to(self.device) for key, value in inputs.items()}
        with self.lock:
            features = _tensor(self.clip.get_text_features(**inputs))
            vectors = _unit(features.float()).cpu().tolist()
        return {
            "ok": True,
            "input": text,
            "terms": terms,
            "captions": captions,
            "prompts": prompts,
            "vectors": vectors,
            # Unity's JsonUtility does not deserialize jagged arrays; also send a flat copy.
            "flatVectors": [component for vector in vectors for component in vector],
            "vectorCount": len(vectors),
            "dim": len(vectors[0]) if vectors else 0,
            "rawResponse": rewritten.get("raw", ""),
            "llmUsed": rewrite_error is None,
            "llmError": rewrite_error,
            "seconds": round(time.time() - started, 3),
            "normalized": True,
        }


def _clean_terms(items: list[str]) -> list[str]:
    cleaned = []
    for item in items:
        token = re.sub(r"\s+", " ", item).strip(" .,:;-").lower()
        if token and len(token) <= 40 and len(token) > 1 and 1 <= len(token.split()) <= 4 and token not in cleaned:
            cleaned.append(token)
    return cleaned[:7]


def _clean_captions(items: list[str]) -> list[str]:
    cleaned = []
    for item in items:
        token = re.sub(r"\s+", " ", item).strip().strip('"')
        if token and len(token) <= 96 and token not in cleaned:
            cleaned.append(token)
    return cleaned[:4]


def make_handler(models: LocalModels):
    class Handler(BaseHTTPRequestHandler):
        server_version = "PavilionSemantic/1.0"

        def _reply(self, code: int, payload: dict[str, Any]) -> None:
            body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Connection", "close")
            self.end_headers()
            self.wfile.write(body)

        def _body(self) -> dict[str, Any]:
            length = int(self.headers.get("Content-Length", "0"))
            if length <= 0 or length > 8_000_000:
                raise ValueError("request body must be 1..8 MB")
            return json.loads(self.rfile.read(length).decode("utf-8"))

        def do_GET(self) -> None:  # noqa: N802
            if self.path.split("?")[0] != "/health":
                self._reply(404, {"ok": False, "error": "not found"})
                return
            self._reply(200, {
                "ok": True, "service": "pavilion-semantic", "clipReady": True, "llmReady": True,
                "clipModel": models.clip_name, "llmModel": models.llm_name,
                "dim": models.dim, "device": str(models.device), "uptimeSeconds": round(time.time() - models.started, 1),
            })

        def do_POST(self) -> None:  # noqa: N802
            try:
                route = self.path.split("?")[0]
                body = self._body()
                if route == "/embed_image":
                    width, height = int(body["width"]), int(body["height"])
                    if not (8 <= width <= 512 and 8 <= height <= 512):
                        raise ValueError("image dimensions must be 8..512")
                    raw = base64.b64decode(body["rgbBase64"])
                    if len(raw) != width * height * 3:
                        raise ValueError("rgbBase64 byte count does not match width*height*3")
                    image = Image.frombytes("RGB", (width, height), raw)
                    vector = models.embed_image(image)
                    self._reply(200, {"ok": True, "embedding": vector, "dim": len(vector), "normalized": True})
                    return
                if route == "/query":
                    text = str(body.get("text", "")).strip()
                    if not text or len(text) > 300:
                        raise ValueError("text must be 1..300 characters")
                    self._reply(200, models.query(text))
                    return
                self._reply(404, {"ok": False, "error": "not found"})
            except Exception as error:  # include a concise reason in the JSON reply
                LOG.exception("Request failed")
                self._reply(400, {"ok": False, "error": str(error)})

    return Handler


def main() -> None:
    root = Path(__file__).resolve().parent
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--models", type=Path, default=root.parent.parent / "Models")
    parser.add_argument("--clip-model", default="clip-vit-base-patch16")
    parser.add_argument("--llm-model", default="Qwen2.5-0.5B-Instruct")
    parser.add_argument("--host", default="127.0.0.1")
    parser.add_argument("--port", type=int, default=8765)
    parser.add_argument("--device", default="auto")
    parser.add_argument("--log-file", type=Path, default=None)
    args = parser.parse_args()
    handlers: list[logging.Handler] = [logging.StreamHandler()]
    if args.log_file:
        args.log_file.parent.mkdir(parents=True, exist_ok=True)
        handlers.append(logging.FileHandler(args.log_file, encoding="utf-8"))
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s", handlers=handlers)
    try:
        models = LocalModels(args.models / args.clip_model, args.models / args.llm_model, args.device)
        server = ThreadingHTTPServer((args.host, args.port), make_handler(models))
        LOG.info("Listening on http://%s:%d", args.host, args.port)
        server.serve_forever()
    except KeyboardInterrupt:
        LOG.info("Stopped")
    except Exception:
        LOG.exception("Service failed to start")
        raise


if __name__ == "__main__":
    main()
