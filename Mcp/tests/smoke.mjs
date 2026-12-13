import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { createServer } from "node:http";
import { createInterface } from "node:readline";
import { fileURLToPath } from "node:url";

const me = {
  id: 123, name: "Test", workspaceId: 456,
  workspaces: [
    { id: 123, name: "Personligt", personal: true, role: "owner" },
    { id: 456, name: "Team", personal: false, role: "viewer" },
  ],
};
const monitors = [{
  id: 1, userId: 123, baseUrl: "https://OLD.example.org/", intervalTime: 60,
  paths: [{ path: "/", checkType: "http" }], rollup: { isUp: true },
}];
const writes = [];
let expired = false;
const api = createServer(async (req, res) => {
  const reply = (status, data) => {
    res.writeHead(status, { "Content-Type": "application/json" });
    res.end(JSON.stringify(data));
  };
  assert.equal(req.headers.authorization, "Bearer test-only");
  if (expired) return reply(401, {});
  const workspace = req.headers["x-workspace-id"];
  if (req.method === "GET" && req.url === "/api/me") {
    assert.equal(workspace, undefined);
    return reply(200, me);
  }
  if (req.method === "GET" && req.url === "/api/monitors/mine?hours=1") {
    assert.ok(["123", "456"].includes(workspace));
    return reply(200, workspace === "123" ? monitors : []);
  }
  assert.equal(workspace, "123");
  assert.equal(req.method, "POST");
  assert.equal(req.url, "/api/monitors");
  let body = "";
  for await (const chunk of req) body += chunk;
  const monitor = { ...JSON.parse(body), userId: 123, id: monitors.length + 1 };
  writes.push(monitor);
  monitors.push(monitor);
  // En anden klient kom først. Ved genlæsning findes værten allerede.
  if (monitor.baseUrl === "race.example.org") return reply(409, {});
  reply(200, monitor);
});
api.listen(0, "127.0.0.1");
await once(api, "listening");

const dll = fileURLToPath(new URL("../bin/Release/net10.0/UptimeDaddy.Mcp.dll", import.meta.url));
const mcp = spawn("dotnet", [dll], {
  env: { ...process.env, UPTIMEDADDY_ACCESS_TOKEN: "test-only",
    UPTIMEDADDY_URL: `http://127.0.0.1:${api.address().port}` },
  stdio: ["pipe", "pipe", "inherit"],
});
const lines = createInterface({ input: mcp.stdout })[Symbol.asyncIterator]();
let sequence = 0;
const send = data => mcp.stdin.write(JSON.stringify({ jsonrpc: "2.0", ...data }) + "\n");
async function rpc(method, params = {}) {
  const id = ++sequence;
  send({ id, method, params });
  for (;;) {
    const { value, done } = await lines.next();
    assert.ok(!done, "MCP afsluttede uden at svare");
    const response = JSON.parse(value);
    if (response.id === undefined) continue;
    assert.equal(response.id, id);
    assert.ifError(response.error);
    return response.result;
  }
}
const call = (name, args = {}) => rpc("tools/call", { name, arguments: args });
function read(result) {
  assert.ok(!result.isError, result.content[0].text);
  return JSON.parse(result.content[0].text);
}

const timeout = setTimeout(() => mcp.kill(), 60_000);
try {
  await rpc("initialize", { protocolVersion: "2025-06-18", capabilities: {},
    clientInfo: { name: "uptime-smoke", version: "1.0" } });
  send({ method: "notifications/initialized" });
  const { tools } = await rpc("tools/list");
  for (const name of ["list_workspaces", "list_monitors", "plan_import", "import_domains"])
    assert.ok(tools.some(tool => tool.name === name), name);
  assert.match(JSON.stringify(read(await call("list_workspaces"))), /Personligt/);
  assert.match(JSON.stringify(read(await call("list_monitors", { workspaceId: 123 }))), /old\.example\.org/i);

  const args = { workspaceId: 123, targets: [
    { host: "old.example.org" }, { host: "APP.example.org", path: "/health" },
    { host: "app.example.org", path: "/health" }, { host: "race.example.org" },
  ] };
  const plan = async input => read(await call("plan_import", input)).planId;
  const planId = await plan(args);
  assert.ok(planId);
  assert.ok((await call("plan_import", { ...args, targets: [{ host: "https://a@b.example.org" }] })).isError);
  assert.ok((await call("import_domains", { ...args, planId: "forkert" })).isError);
  assert.ok((await call("import_domains", { ...args, intervalSeconds: 600, planId })).isError);
  const viewer = { ...args, workspaceId: 456 };
  const preview = await call("plan_import", viewer);
  if (!preview.isError)
    assert.ok((await call("import_domains", { ...viewer, planId: read(preview).planId })).isError);
  assert.equal(writes.length, 0);

  const result = read(await call("import_domains", { ...args, planId }));
  assert.deepEqual(result.created, ["app.example.org"]);
  assert.deepEqual(writes.map(m => m.baseUrl).sort(), ["app.example.org", "race.example.org"]);
  const app = writes.find(m => m.baseUrl === "app.example.org");
  assert.equal(app.intervalTime, 300);
  assert.equal(app.paths[0].path, "/health");
  const repeated = read(await call("import_domains", { ...args, planId: await plan(args) }));
  assert.deepEqual(repeated.created, []);
  assert.equal(writes.length, 2);
  expired = true;
  assert.ok((await call("list_workspaces")).isError);
  console.log("UptimeDaddy MCP bestod importtesten via stdio og et lokalt API.");
} finally {
  clearTimeout(timeout);
  mcp.kill();
  api.close();
}
