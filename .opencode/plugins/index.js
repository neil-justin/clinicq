import fs from "node:fs";
import path from "node:path";

const blockedWrites = [
  /(^|\/)(?:\.env(?:\.[^/]*)?|\.neon|\.opencode|secrets)(\/|$)/i,
  /(^|\/)terraform\.tfvars$/i,
  /\.(?:tfstate[^/]*|tfplan|pem|key)$/i,
  /(^|\/)(?:\.aws|\.ssh|\.config\/gcloud|\.azure|\.kube|\.gnupg)(\/|$)/i,
];

const FEATURE_PREFIX = "web/src/app/features/";

function uiScreenKey(relativePath) {
  const rest = relativePath.slice(FEATURE_PREFIX.length);
  const parts = rest.split("/");
  if (parts.length < 2) return null;
  const slice = parts[0];
  const name = parts[parts.length - 1];
  if (name.endsWith(".routes.ts")) return slice;
  let base = name;
  for (const suffix of [".spec.ts", ".ts", ".html", ".css", ".scss"]) {
    if (base.endsWith(suffix)) {
      base = base.slice(0, -suffix.length);
      break;
    }
  }
  return base.endsWith(".routes") ? slice : `${slice}/${base}`;
}

function readLines(file) {
  try {
    return fs
      .readFileSync(file, "utf8")
      .split(/\r?\n/)
      .map((line) => line.trim())
      .filter((line) => line && !line.startsWith("#"));
  } catch {
    return [];
  }
}

function hasUiApproval(directory, file) {
  const resolved = path.isAbsolute(file) ? file : path.resolve(directory, file);
  const relative = path.relative(directory, resolved).split(path.sep).join("/");
  if (!relative.startsWith(FEATURE_PREFIX)) return true;
  const key = uiScreenKey(relative);
  if (!key) return true;
  const legacy = readLines(path.join(directory, "design", "screens", "legacy.txt"));
  if (legacy.includes(key)) return true;
  return fs.existsSync(path.join(directory, "design", "screens", key, "approved.md"));
}

function block(tool, args, directory) {
  if (tool === "write" || tool === "edit" || tool === "patch") {
    const file = args?.filePath ?? args?.path ?? "";
    if (typeof file !== "string" || !file) return;
    if (blockedWrites.some((re) => re.test(file))) {
      throw new Error(`Blocked by clinic guardrails (protected config file): ${file}`);
    }
    if (!hasUiApproval(directory, file)) {
      const resolved = path.isAbsolute(file) ? file : path.resolve(directory, file);
      const relative = path.relative(directory, resolved).split(path.sep).join("/");
      const key = uiScreenKey(relative);
      throw new Error(
        `Blocked by clinic guardrails (UI mockup gate): ${relative}. ` +
          `Create 3 mockups, get owner approval, then add design/screens/${key}/approved.md before editing feature UI.`,
      );
    }
  }
}

function summarize(tool, args) {
  if (tool === "shell" || tool === "bash") {
    return { command: typeof args?.command === "string" ? args.command.slice(0, 1000) : "" };
  }
  if (tool === "write" || tool === "edit" || tool === "patch") {
    return { path: args?.filePath ?? args?.path ?? "" };
  }
  return null;
}

function audit(directory, tool, args, sessionID, agent) {
  const target = summarize(tool, args);
  if (!target) return;

  try {
    const root = directory && fs.existsSync(path.join(directory, ".opencode")) ? directory : process.cwd();
    const file = path.join(root, ".opencode", "audit.log");
    const record = {
      timestamp: new Date().toISOString(),
      tool,
      agent: agent ?? "unknown",
      sessionID: sessionID ?? "unknown",
      ...target,
    };
    fs.appendFileSync(file, `${JSON.stringify(record)}\n`);
  } catch {
    // Audit logging is supplementary; never fail a tool call because logging failed.
  }
}

const plugin = {
  id: "clinic-guard",

  async setup(ctx) {
    if (!ctx?.tool?.hook) return;
    await ctx.tool.hook("execute.before", async (event) => {
      const tool = event?.tool ?? "";
      const args = event?.input ?? {};
      const directory = ctx.directory ?? ctx.location?.directory ?? process.cwd();
      audit(directory, tool, args, event?.sessionID, event?.agent);
      block(tool, args, directory);
    });
  },

  async server({ directory } = {}) {
    return {
      "tool.execute.before": async (input, output) => {
        const tool = input?.tool ?? "";
        const args = output?.args ?? {};
        audit(directory ?? process.cwd(), tool, args, input?.sessionID, "v1");
        block(tool, args, directory ?? process.cwd());
      },
    };
  },
};

export default plugin;
