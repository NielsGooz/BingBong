# The models are part of the image, so a server without internet can speak too. Every file is pinned to one version and checked.
FROM python:3.13-slim
RUN apt-get update && apt-get install -y --no-install-recommends espeak-ng && rm -rf /var/lib/apt/lists/*
RUN pip install --no-cache-dir --only-binary :all: onnxruntime==1.32.0 numpy==2.5.5
WORKDIR /app

# Dutch: Canora Dutch by EmpirioLabs, Apache 2.0.
ARG NL=https://huggingface.co/empiriolabsai/canora-dutch/resolve/4a4920ea737fc14af4d33eaba01271757ba967e3
ADD --chmod=444 --checksum=sha256:b4079ba854cfe20f517ac732f5141b26e28d896e06cf840bc3d79a38a5255dd8 ${NL}/onnx/model.onnx nl.onnx
ADD --chmod=444 --checksum=sha256:ea13be137cb0f50867422512b43e05ef03152a4a3fe03f6a1ddb6950571f4ddb ${NL}/voices/noor.bin noor.bin
ADD --chmod=444 --checksum=sha256:906707ad91d1ae30f19fff2b7336e51ef3ef7b7ac7d6f385a60a61fe3785cfd9 ${NL}/voices/daan.bin daan.bin
ADD --chmod=444 --checksum=sha256:7654405b8da9293e8ecc3371c3ea4a3c18f1df952826921e5b6ff2f3849f1af9 ${NL}/g2p_nl.py g2p_nl.py
ADD --chmod=444 --checksum=sha256:e4da95d48ae0f937adeda8dd99a804941913327e6d7607a7a15de11abb69a120 ${NL}/config.json config.json

# English: Kokoro 82M by hexgrad, Apache 2.0.
ARG EN=https://huggingface.co/onnx-community/Kokoro-82M-v1.0-ONNX/resolve/1939ad2a8e416c0acfeecc08a694d14ef25f2231
ADD --chmod=444 --checksum=sha256:8fbea51ea711f2af382e88c833d9e288c6dc82ce5e98421ea61c058ce21a34cb ${EN}/onnx/model.onnx en.onnx
ADD --chmod=444 --checksum=sha256:d583ccff3cdca2f7fae535cb998ac07e9fcb90f09737b9a41fa2734ec44a8f0b ${EN}/voices/af_heart.bin heart.bin
ADD --chmod=444 --checksum=sha256:1d1f21dd8da39c30705cd4c75d039d265e9bc4a2a93ed09bc9e1b1225eb95ba1 ${EN}/voices/am_michael.bin michael.bin

COPY server.py .
USER nobody
ENV PYTHONDONTWRITEBYTECODE=1
CMD ["python", "server.py"]
