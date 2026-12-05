// Test-only adapter for frozen T1; copy into the pinned Pi coding-agent/test directory.
// No process tool, no writes by agent, no credentials or network inference.
import { mkdtemp, readFile, writeFile, rm, readdir } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { agentLoop } from "@earendil-works/pi-agent-core";
import { createAssistantMessageEventStream, type AssistantMessage, type Message, type Model } from "@earendil-works/pi-ai";
import { expect, it } from "vitest";
import { createReadTool } from "../src/core/tools/read.ts";

it("M9 T1 selected read, no mutation", async () => {
    const root = await mkdtemp(join(tmpdir(), "pi-m9-read-"));
    const path = join(root, "Fixture.txt");
    const initial = "bounded fixture content\n";
    try {
        await writeFile(path, initial);
        let reads = 0, turns = 0;
        const guard = (requested: string) => {
            if (requested !== path) throw new Error("Only the selected fixture file is permitted");
        };
        const read = createReadTool(root, { operations: {
            access: async p => { guard(p); },
            readFile: async p => { guard(p); reads++; return readFile(p); },
        } });
        const model: Model<"openai-responses"> = {
            id: "mock", name: "mock", api: "openai-responses", provider: "openai", baseUrl: "https://example.invalid",
            reasoning: false, input: ["text"], cost: { input: 0, output: 0, cacheRead: 0, cacheWrite: 0 },
            contextWindow: 8192, maxTokens: 2048,
        };
        const signal = AbortSignal.timeout(15000);
        const stream = agentLoop([{ role: "user", content: "read", timestamp: Date.now() }],
            { messages: [], tools: [read] },
            { model, convertToLlm: messages => messages as Message[] }, signal,
            (_model, context) => {
                const turn = ++turns;
                expect(turn).toBeLessThanOrEqual(2);
                if (turn === 2) {
                    const result = context.messages.find(m => m.role === "toolResult");
                    expect(result && result.role === "toolResult" && result.toolCallId).toBe("read-1");
                    expect(JSON.stringify(result)).toContain("bounded fixture content");
                }
                const events = createAssistantMessageEventStream();
                const reason = turn === 1 ? "toolUse" : "stop";
                const message: AssistantMessage = {
                    role: "assistant", api: "openai-responses", provider: "openai", model: "mock", timestamp: Date.now(),
                    usage: { input: turn === 1 ? 3 : 4, output: turn === 1 ? 4 : 5, cacheRead: 0, cacheWrite: 0,
                        totalTokens: turn === 1 ? 7 : 9, cost: { input: 0, output: 0, cacheRead: 0, cacheWrite: 0, total: 0 } },
                    stopReason: reason, content: turn === 1
                        ? [{ type: "toolCall", id: "read-1", name: "read", arguments: { path: "Fixture.txt", limit: 8 } }]
                        : [{ type: "text", text: "Fixture read completed." }],
                };
                queueMicrotask(() => events.push({ type: "done", reason, message }));
                return events;
            });
        const events = [];
        for await (const e of stream) events.push(e);
        const result = await stream.result();
        expect(turns).toBe(2);
        expect(reads).toBe(1);
        expect(events.filter(e => e.type === "tool_execution_start")).toHaveLength(1);
        expect(result.filter(m => m.role === "toolResult")).toHaveLength(1);
        expect(await readFile(path, "utf8")).toBe(initial);
        expect(await readdir(root)).toEqual(["Fixture.txt"]);
        expect(result.at(-1)?.role).toBe("assistant");
    } finally { await rm(root, { recursive: true, force: true }); }
});
