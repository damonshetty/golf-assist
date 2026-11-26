#!/usr/bin/env python3
"""One tiny chat call and one tiny embeddings call. Prints status and model names only. Never prints the key."""
import json
import os
import sys
import urllib.error
import urllib.request

ENDPOINT = os.environ.get("GolfAssist__Ai__AzureOpenAIEndpoint", "https://aif-shared-uksouth-damon.services.ai.azure.com/").rstrip("/")
CHAT_DEPLOYMENT = os.environ.get("GolfAssist__Ai__AzureChatDeployment", "gpt-4.1-mini")
EMBED_DEPLOYMENT = os.environ.get("GolfAssist__Ai__AzureEmbeddingDeployment", "text-embedding-3-small")
KEY = os.environ.get("AZURE_OPENAI_API_KEY", "")

def post(url: str, payload: dict) -> tuple[int, dict]:
    data = json.dumps(payload).encode()
    req = urllib.request.Request(url, data=data, method="POST")
    req.add_header("Content-Type", "application/json")
    req.add_header("api-key", KEY)
    try:
        with urllib.request.urlopen(req, timeout=30) as res:
            body = json.loads(res.read().decode())
            return res.status, body
    except urllib.error.HTTPError as e:
        try:
            body = json.loads(e.read().decode())
        except Exception:
            body = {}
        return e.code, body

def model_of(body: dict, fallback: str) -> str:
    if "model" in body and isinstance(body["model"], str) and body["model"]:
        return body["model"]
    # embeddings often put the model on data rows only; chat has model at the top
    return fallback

def err_code(body: dict) -> str:
    err = body.get("error")
    if isinstance(err, dict):
        return str(err.get("code") or err.get("type") or "error")
    if isinstance(err, str):
        return err[:80]
    return "error"

def main() -> int:
    if not KEY:
        print("AZURE_OPENAI_API_KEY is not set; no request was sent.")
        return 2
    chat_url = f"{ENDPOINT}/openai/v1/chat/completions"
    emb_url = f"{ENDPOINT}/openai/v1/embeddings"
    chat_status, chat_body = post(chat_url, {
        "model": CHAT_DEPLOYMENT,
        "messages": [{"role": "user", "content": "Reply with the single word pong."}],
        "max_tokens": 5,
        "temperature": 0,
    })
    emb_status, emb_body = post(emb_url, {
        "model": EMBED_DEPLOYMENT,
        "input": ["ping"],
    })
    chat_ok = chat_status == 200
    emb_ok = emb_status == 200
    chat_model = model_of(chat_body, CHAT_DEPLOYMENT) if chat_ok else err_code(chat_body)
    emb_model = model_of(emb_body, EMBED_DEPLOYMENT) if emb_ok else err_code(emb_body)
    # embeddings: report dimensions only as a sanity check, not the vector
    dims = 0
    if emb_ok:
        try:
            dims = len(emb_body["data"][0]["embedding"])
        except Exception:
            dims = 0
    print(f"chat: status={chat_status} model={chat_model}")
    print(f"embeddings: status={emb_status} model={emb_model}" + (f" dimensions={dims}" if dims else ""))
    return 0 if chat_ok and emb_ok else 1

if __name__ == "__main__":
    raise SystemExit(main())
