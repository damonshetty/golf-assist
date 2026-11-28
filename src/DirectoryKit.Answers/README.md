# DirectoryKit.Answers

"Ask about this venue" for any directory: answers a visitor's question about ONE listing from that listing's checked
facts only. Every answer carries its sources (official URL + checked date). Anything the listing doesn't say gets
"the listing doesn't say …", never a guess. Questions about other venues, general chat and instruction-injection get
an out-of-scope or refusal reply. Site wording and topics come from a JSON profile (`data/listing-facts/ukgolfmap.answer-profile.json`).

Optional: pass a Microsoft.Extensions.AI `IChatClient` to have a model re-phrase the facts. The model sees only the
facts (never the raw question), and its output must pass `FactGuard` (every £, number and URL must be in the cited
facts) or the deterministic text is served (`mode: llm-fallback`). Golf Assist wires no model here: Azure stays mock.
