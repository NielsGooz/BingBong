"""Turns a short text into speech. Canora speaks Dutch, Kokoro English. Both are the same kind of model, so one function runs both.

POST /speak {"text": "...", "voice": "noor"} answers 16-bit mono sound at 24 kHz, without a header.
Nothing is stored, and no text is logged.
"""
import json
import os
import re
import subprocess
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import numpy as np
import onnxruntime as ort

from g2p_nl import DutchG2P, Espeak, chunk, clean_spaces, join_chunks, to_vocab, unify_punctuation

HERE = os.path.dirname(os.path.abspath(__file__))
VOICES = {"noor": "nl", "daan": "nl", "heart": "en", "michael": "en"}
VOCAB = json.load(open(f"{HERE}/config.json", encoding="utf-8"))["vocab"]
LONGEST = 400  # The models take 510 symbols at once.

# espeak-ng writes English sounds in another way than Kokoro learned them. The table comes from hexgrad/misaki (Apache 2.0).
ENGLISH = sorted(
    {"ʔˌn̩": "ʔn", "ʔn̩": "ʔn", "a^ɪ": "I", "a^ʊ": "W", "d^ʒ": "ʤ", "e^ɪ": "A", "e": "A", "t^ʃ": "ʧ", "ɔ^ɪ": "Y", "ə^l": "ᵊl",
     "ʲo": "jo", "ʲə": "jə", "ʲ": "", "ɚ": "əɹ", "r": "ɹ", "x": "k", "ç": "k", "ɐ": "ə", "ɬ": "l", "̃": ""}.items(),
    key=lambda pair: -len(pair[0]))
ENGLISH += [("o^ʊ", "O"), ("ɜːɹ", "ɜɹ"), ("ɜː", "ɜɹ"), ("ɪə", "iə"), ("ː", ""), ("o", "ɔ"), ("ɾ", "T"), ("ʔ", "t"), ("^", ""), ("ɹɹ", "ɹ")]


class EnglishEspeak(Espeak):
    def _run(self, lines):
        done = subprocess.run([self.bin, "-q", "--ipa", "--tie=^", "-v", self.voice, "-b", "1"], input="\n".join(lines) + "\n",
                              capture_output=True, text=True, encoding="utf-8", check=True)
        return [line.strip() for line in done.stdout.splitlines() if line.strip()]


class EnglishG2P:
    def __init__(self):
        self.espeak = EnglishEspeak("en-us")

    def __call__(self, text):
        pairs = chunk(unify_punctuation(text))
        sounds = join_chunks(self.espeak([words for words, _ in pairs]), [mark for _, mark in pairs])
        sounds = re.sub(r"(\S)̩", r"ᵊ\1", sounds)
        for old, new in ENGLISH:
            sounds = sounds.replace(old, new)
        return to_vocab(sounds), None


ort.disable_telemetry_events()


def load(language):
    options = ort.SessionOptions()
    # The sound engine runs on the same computer and goes first.
    options.intra_op_num_threads = min(4, os.cpu_count() or 1)
    return ort.InferenceSession(f"{HERE}/{language}.onnx", options, providers=["CPUExecutionProvider"])


MODELS = {language: load(language) for language in ("nl", "en")}
SOUNDS = {"nl": DutchG2P(), "en": EnglishG2P()}
STYLES = {name: np.fromfile(f"{HERE}/{name}.bin", dtype=np.float32).reshape(510, 1, 256) for name in VOICES}
ONE = threading.Lock()


def pieces(sounds):
    """Cuts a long text at the end of a sentence, or else at a comma or a space."""
    while len(sounds) > LONGEST:
        head = sounds[:LONGEST]
        at = next((i for marks in (".!?…", ",;:—", " ") if (i := max(head.rfind(m + " " if m != " " else m) for m in marks)) > 0), LONGEST - 1)
        yield sounds[:at + 1].strip()
        sounds = sounds[at + 1:].strip()
    if sounds:
        yield sounds


def speak(text, voice):
    language = VOICES[voice]
    sounds, _ = SOUNDS[language](clean_spaces(re.sub(r"[\x00-\x1f\x7f]", " ", text)))
    said = [MODELS[language].run(None, {
        "input_ids": np.array([[0, *(VOCAB[s] for s in piece if s in VOCAB), 0]], dtype=np.int64),
        "style": STYLES[voice][len(piece) - 1],
        "speed": np.ones(1, dtype=np.float32),
    })[0].reshape(-1) for piece in pieces(sounds)]
    return np.concatenate(said) if said else np.zeros(0, dtype=np.float32)


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def answer(self, status, body=b"", kind="text/plain"):
        self.send_response(status)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        self.answer(200 if self.path == "/healthz" else 404)

    def do_POST(self):
        size = int(self.headers.get("Content-Length") or 0)
        if self.path != "/speak" or not 0 < size <= 10_000:
            self.close_connection = True
            return self.answer(400)
        try:
            ask = json.loads(self.rfile.read(size))
            text, voice = ask["text"], ask["voice"]
        except (ValueError, KeyError, TypeError):
            return self.answer(400)
        if not isinstance(text, str) or len(text) > 1000 or voice not in VOICES:
            return self.answer(400)
        with ONE:
            sound = speak(text, voice)
        if not len(sound):
            return self.answer(422)
        self.answer(200, (np.clip(sound, -1, 1) * 32767).astype("<i2").tobytes(), "application/octet-stream")

    def log_message(self, *_):
        pass


if __name__ == "__main__":
    for voice in VOICES:
        speak("Hallo." if VOICES[voice] == "nl" else "Hello.", voice)  # The first time is slow.
    print("ready", flush=True)
    ThreadingHTTPServer(("", 8080), Handler).serve_forever()
