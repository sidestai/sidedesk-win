import assert from "node:assert/strict";
import { test } from "node:test";
import { buildRequest, buildNotification, parseLine } from "../src/jsonrpc.ts";

test("构造请求/通知帧", () => {
  const req = JSON.parse(buildRequest(1, "initialize", { a: 1 }));
  assert.equal(req.jsonrpc, "2.0");
  assert.equal(req.id, 1);
  assert.equal(req.method, "initialize");
  assert.deepEqual(req.params, { a: 1 });
  const ntf = JSON.parse(buildNotification("initialized"));
  assert.equal(ntf.id, undefined);
  assert.equal(ntf.method, "initialized");
});

test("解析：请求/响应/通知三分", () => {
  const req = parseLine('{"jsonrpc":"2.0","id":2,"method":"session/prompt","params":{}}');
  assert.equal(req?.kind, "request");
  const ntf = parseLine('{"jsonrpc":"2.0","method":"session/update","params":{"update":{}}}');
  assert.equal(ntf?.kind, "notification");
  const res = parseLine('{"jsonrpc":"2.0","id":2,"result":{"sessionId":"s1"}}');
  assert.equal(res?.kind, "response");
  assert.deepEqual(res?.result, { sessionId: "s1" });
  const errRes = parseLine('{"jsonrpc":"2.0","id":3,"error":{"code":-32000,"message":"boom"}}');
  assert.equal(errRes?.error?.message, "boom");
});

test("解析：噪声行返回 null", () => {
  assert.equal(parseLine(""), null);
  assert.equal(parseLine("   "), null);
  assert.equal(parseLine("npm warn deprecated foo"), null);
  assert.equal(parseLine("[1,2,3]"), null);
  assert.equal(parseLine('"string"'), null);
});
