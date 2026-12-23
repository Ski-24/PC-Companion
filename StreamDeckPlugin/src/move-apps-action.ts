import streamDeck, { action, KeyAction, KeyDownEvent, SingletonAction, WillAppearEvent, WillDisappearEvent } from "@elgato/streamdeck";
import { spawn } from "node:child_process";
import { createConnection } from "node:net";
import { setTimeout as delay } from "node:timers/promises";
import { CommandSettings, resolveExe } from "./command-action";

const PIPE = "\\\\.\\pipe\\PCCompanion_CmdPipe";
const DOUBLE_PRESS_MS = 500;

type MoveAppsState = {
	app: string | null;
	selection: string | null;
	hasDestination: boolean;
	moved: boolean;
};

type MoveAppsKey = {
	action: KeyAction<CommandSettings>;
	state?: MoveAppsState;
	title?: string;
	press?: { timer: ReturnType<typeof setTimeout>; selection: string | null };
	busy: boolean;
};

type MoveAppsCommandPrefix = "move-apps" | "bring-apps-back" | "move-apps:all";

abstract class AppTransferAction extends SingletonAction<CommandSettings> {
	private readonly keys = new Map<string, MoveAppsKey>();
	private refreshing = false;

	constructor(private readonly commandPrefix: MoveAppsCommandPrefix, private readonly defaultTitle: string) {
		super();
		setInterval(() => void this.refreshKeys(), 2500).unref();
	}

	override async onWillAppear(ev: WillAppearEvent<CommandSettings>): Promise<void> {
		if (!ev.action.isKey()) return;
		this.keys.set(ev.action.id, { action: ev.action, busy: false });
		await this.refreshKeys();
	}

	override onWillDisappear(ev: WillDisappearEvent<CommandSettings>): void {
		const key = this.keys.get(ev.action.id);
		clearTimeout(key?.press?.timer);
		this.keys.delete(ev.action.id);
	}

	override async onKeyDown(ev: KeyDownEvent<CommandSettings>): Promise<void> {
		const key = this.keys.get(ev.action.id);
		if (!key || key.busy || ev.payload.isInMultiAction) return;

		if (this.commandPrefix === "move-apps:all") {
			// Never reverse the direction shown on a key if the desktop has changed.
			await this.run(key, key.state?.selection ?? "auto", ev.payload.settings.exePath);
			return;
		}

		if (key.press) {
			const { timer, selection } = key.press;
			clearTimeout(timer);
			key.press = undefined;
			if (selection) await this.run(key, `move:${selection}`, ev.payload.settings.exePath);
			else await this.run(key, "status", ev.payload.settings.exePath);
			return;
		}

		const timer = setTimeout(() => {
			key.press = undefined;
			void this.run(key, "next", ev.payload.settings.exePath);
		}, DOUBLE_PRESS_MS);
		key.press = { timer, selection: key.state?.selection ?? null };
	}

	private async run(key: MoveAppsKey, command: string, exePath?: string): Promise<void> {
		key.busy = true;
		try {
			let state: MoveAppsState;
			try {
				state = await requestState(this.commandPrefix, command);
			} catch (err) {
				// Only start the tray app if the connection could not be opened. Never
				// retry a move or carry a selection across a PC Companion restart.
				if ((err as NodeJS.ErrnoException).code !== "ENOENT") throw err;
				await startCompanion(exePath);
				state = await firstAvailableState(this.commandPrefix);
			}
			if (this.commandPrefix === "move-apps:all" && command === "auto" && state.selection)
				state = await requestState(this.commandPrefix, state.selection);
			await this.render(key, state);
			if (this.keys.get(key.action.id) !== key) return;
			const transfer = command.startsWith("move:") || this.commandPrefix === "move-apps:all";
			if (transfer && state.moved) await key.action.showOk();
			else if (transfer || !state.app) await key.action.showAlert();
		} catch (err) {
			streamDeck.logger.debug(`${this.defaultTitle} command failed`, err);
			await this.render(key).catch(() => undefined);
			if (this.keys.get(key.action.id) === key) await key.action.showAlert().catch(() => undefined);
		} finally {
			key.busy = false;
		}
	}

	private async refreshKeys(): Promise<void> {
		if (this.refreshing || !this.keys.size || [...this.keys.values()].some(key => key.press || key.busy)) return;
		this.refreshing = true;
		try {
			const state = await requestState(this.commandPrefix, "status").catch(() => undefined);
			await Promise.all([...this.keys.values()].filter(key => !key.press && !key.busy)
				.map(key => this.render(key, state)));
		} catch (err) {
			streamDeck.logger.debug(`${this.defaultTitle} status refresh failed`, err);
		} finally {
			this.refreshing = false;
		}
	}

	private async render(key: MoveAppsKey, state?: MoveAppsState): Promise<void> {
		if (this.keys.get(key.action.id) !== key) return;
		const title = state?.app ? appTitle(state.app) : !state ? this.defaultTitle :
			state.hasDestination ? "No apps" : "One display";
		if (key.title !== title) {
			await key.action.setTitle(title);
			key.title = title;
		}
		key.state = state;
	}
}

@action({ UUID: "com.abdulla.pccompanion.move-all-apps" })
export class MoveAllApps extends AppTransferAction {
	constructor() {
		super("move-apps:all", "Move All");
	}
}

@action({ UUID: "com.abdulla.pccompanion.move-apps" })
export class MoveApps extends AppTransferAction {
	constructor() {
		super("move-apps", "Move Apps");
	}
}

@action({ UUID: "com.abdulla.pccompanion.bring-apps-back" })
export class BringAppsBack extends AppTransferAction {
	constructor() {
		super("bring-apps-back", "Bring Apps Back");
	}
}

function appTitle(app: string): string {
	const name = app.replace(/^(Google |Microsoft |Mozilla )/i, "").replace(/\s+/g, " ").trim();
	if (name.length <= 12) return name;
	return name.length <= 23 && name.includes(" ") ? name.replace(/ (\S+)$/, "\n$1") : name.slice(0, 12) + "…";
}

async function requestState(commandPrefix: MoveAppsCommandPrefix, command: string): Promise<MoveAppsState> {
	for (let attempt = 0; ; attempt++) {
		try {
			return await exchangeState(`${commandPrefix}:${command}`);
		} catch (err) {
			if (attempt >= 4 || (err as NodeJS.ErrnoException).code !== "EBUSY") throw err;
			await delay(75);
		}
	}
}

function exchangeState(command: string): Promise<MoveAppsState> {
	return new Promise((resolve, reject) => {
		const socket = createConnection(PIPE);
		let connected = false;
		socket.setEncoding("utf8");
		socket.setTimeout(2400, () => socket.destroy(new Error("PC Companion response timed out")));
		socket.once("connect", () => {
			connected = true;
			socket.write(`${command}\n`);
		});
		socket.once("error", (err) => reject(connected ? new Error("PC Companion disconnected", { cause: err }) : err));
		socket.once("close", () => reject(new Error("PC Companion closed the pipe")));
		let buffer = "";
		socket.on("data", (chunk: string) => {
			buffer += chunk;
			const end = buffer.indexOf("\n");
			if (end < 0) return;
			try {
				resolve(JSON.parse(buffer.slice(0, end)) as MoveAppsState);
			} catch (err) {
				reject(err);
			} finally {
				socket.destroy();
			}
		});
	});
}

function startCompanion(exePath?: string): Promise<void> {
	return new Promise((resolve, reject) => {
		const process = spawn(resolveExe(exePath), ["--startup"], { detached: true, stdio: "ignore", windowsHide: true });
		process.once("error", reject);
		process.once("spawn", () => {
			process.unref();
			resolve();
		});
	});
}

async function firstAvailableState(commandPrefix: MoveAppsCommandPrefix): Promise<MoveAppsState> {
	for (let attempt = 0; ; attempt++) {
		try {
			return await requestState(commandPrefix, "status");
		} catch (err) {
			if (attempt >= 12 || (err as NodeJS.ErrnoException).code !== "ENOENT") throw err;
			await delay(150);
		}
	}
}
