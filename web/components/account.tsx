"use client";
import { useEffect, useState, type ComponentProps, type FormEvent, type ReactNode } from "react";
import { Backdrop } from "./backdrop";
import { Dialog, DialogContent, DialogDescription, DialogTitle } from "@/components/ui/dialog";
import { Switch } from "@/components/ui/switch";
import { call, PERMISSIONS, readSession, useEngine, type Permission, type User } from "@/lib/engine";

const EXPLAIN: Record<Permission, string> = {
  music: "Pause, and the station while the week plan is off",
  volume: "Only the volume knob",
  sound: "Equaliser and presets",
  plan: "Week plan, alarms and the list of stations",
  library: "Upload and delete music and sounds, make playlists",
  effects: "Play a sound effect that everyone hears",
  intercom: "Hold to talk, to everyone",
  announce: "Let a voice read a text to everyone",
  users: "Accounts, permissions and the activity log",
};
const ALL = Object.keys(PERMISSIONS) as Permission[];

/** Sends a form and keeps the server's answer next to it. */
function useForm(send: (fields: Record<string, string>) => Promise<unknown>) {
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const onSubmit = async (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    const form = e.currentTarget;
    setBusy(true);
    setError("");
    try {
      await send(Object.fromEntries(new FormData(form)) as Record<string, string>);
      form.reset();
    } catch (x) {
      setError((x as Error).message);
    } finally {
      setBusy(false);
    }
  };
  return { error, busy, onSubmit };
}

const Field = ({ label, ...input }: { label: string } & ComponentProps<"input">) => (
  <label className="field">
    <span>{label}</span>
    <input required {...input} />
  </label>
);
const NewPassword = ({ label = "Password, at least 8 characters", name = "password" }) => (
  <Field label={label} name={name} type="password" minLength={8} maxLength={200} autoComplete="new-password" />
);

function Sheet({ title, text, wide, close, children }: { title: string; text?: string; wide?: boolean; close: () => void; children: ReactNode }) {
  return (
    <Dialog open onOpenChange={(o) => !o && close()}>
      <DialogContent className={wide ? "sheet wide" : "sheet"}>
        <DialogTitle>{title}</DialogTitle>
        {text && <DialogDescription>{text}</DialogDescription>}
        {children}
      </DialogContent>
    </Dialog>
  );
}

/** The very first screen of a fresh install. The server closes it for good after the first account. */
export function Setup() {
  const form = useForm(async (f) => {
    if (f.password !== f.again) throw new Error("The two passwords are not the same.");
    try {
      await call("POST", "setup", { name: f.name, password: f.password });
    } finally {
      await readSession();
    }
  });
  return (
    <main className="speaker setup">
      <Backdrop lit />
      <header>
        <span className="badge">BingBong</span>
        <span className="zone">First-time setup</span>
      </header>
      <div className="speaker-text">
        <h1>Hello</h1>
        <p>Make the first account. It may do everything, and it adds the other people.</p>
      </div>
      <form className="sheet" onSubmit={form.onSubmit}>
        <Field label="Your name" name="name" maxLength={40} autoComplete="username" autoFocus />
        <NewPassword />
        <NewPassword label="The same password again" name="again" />
        {form.error && <p role="alert">{form.error}</p>}
        <button className="key primary" disabled={form.busy}>
          Make admin account
        </button>
      </form>
    </main>
  );
}

export function SignIn({ close }: { close: () => void }) {
  const form = useForm(async (f) => {
    await call("POST", "login", f);
    await readSession();
    close();
  });
  return (
    <Sheet title="Sign in" text="Listening needs no account. Changing things does." close={close}>
      <form onSubmit={form.onSubmit}>
        <Field label="Name" name="name" maxLength={40} autoComplete="username" />
        <Field label="Password" name="password" type="password" autoComplete="current-password" />
        {form.error && <p role="alert">{form.error}</p>}
        <footer>
          <button className="key primary" disabled={form.busy}>
            Sign in
          </button>
        </footer>
      </form>
    </Sheet>
  );
}

export function Account({ close, go }: { close: () => void; go: (panel: "users" | "activity") => void }) {
  const me = useEngine((s) => s.me);
  const [saved, setSaved] = useState(false);
  const form = useForm(async (f) => {
    setSaved(false);
    await call("PUT", "password", f);
    setSaved(true);
  });
  if (!me) return null;
  return (
    <Sheet
      title={me.name}
      text={me.permissions.length ? `You may change: ${me.permissions.map((p) => PERMISSIONS[p].toLowerCase()).join(", ")}.` : "You may listen. Ask a user manager if you need more."}
      close={close}
    >
      {me.permissions.includes("users") && (
        <div className="pair">
          <button className="key" onClick={() => go("users")}>
            Users
          </button>
          <button className="key" onClick={() => go("activity")}>
            Activity
          </button>
        </div>
      )}
      <form onSubmit={form.onSubmit}>
        <Field label="Current password" name="current" type="password" autoComplete="current-password" />
        <NewPassword label="New password, at least 8 characters" name="next" />
        {form.error && <p role="alert">{form.error}</p>}
        <p role="status">{saved && "Password changed. Your other devices are signed out."}</p>
        <footer>
          <button
            type="button"
            className="key danger"
            onClick={async () => {
              await call("POST", "logout").catch(() => {});
              await readSession();
              close();
            }}
          >
            Sign out
          </button>
          <button className="key" disabled={form.busy}>
            Change password
          </button>
        </footer>
      </form>
    </Sheet>
  );
}

function Permissions({ value, onChange }: { value: Permission[]; onChange: (p: Permission[]) => void }) {
  return (
    <div className="permissions">
      {ALL.map((p) => (
        <label key={p}>
          <Switch checked={value.includes(p)} onCheckedChange={(on) => onChange(on ? [...value, p] : value.filter((x) => x !== p))} aria-label={PERMISSIONS[p]} />
          <b>{PERMISSIONS[p]}</b>
          <span>{EXPLAIN[p]}</span>
        </label>
      ))}
    </div>
  );
}

export function Users({ close }: { close: () => void }) {
  // `me` is new after every account change by anyone, so the list is read again then.
  const me = useEngine((s) => s.me);
  const [users, setUsers] = useState<User[]>([]);
  const [error, setError] = useState("");
  const [done, setDone] = useState("");
  const [doomed, setDoomed] = useState<number | null>(null);
  const [fresh, setFresh] = useState<Permission[]>(["music", "volume"]);

  const read = () => call<User[]>("GET", "users").then(setUsers, (e: Error) => setError(e.message));
  useEffect(() => void read(), [me]);
  const act = async (text: string, method: string, path: string, body?: unknown) => {
    setError("");
    setDone("");
    try {
      await call(method, path, body);
      setDone(text);
    } catch (e) {
      setError((e as Error).message);
    }
    await read();
  };
  const add = useForm(async (f) => {
    await call("POST", "users", { name: f.name, password: f.password, permissions: fresh });
    setDone(`${f.name} can sign in now.`);
    setFresh(["music"]);
    await read();
  });

  return (
    <Sheet title="Users" text="Everyone can listen. An account decides what someone may change." wide close={close}>
      <div className="people">
        {users.map((u) => (
          <details key={u.id} name="people" data-blocked={u.blocked}>
            <summary>
              <b>{u.name}</b>
              <span>{u.blocked ? "Blocked" : u.permissions.map((p) => PERMISSIONS[p]).join(", ") || "Listens only"}</span>
            </summary>
            <Permissions value={u.permissions} onChange={(permissions) => act("", "PUT", `users/${u.id}`, { permissions, blocked: u.blocked })} />
            <form
              className="reset"
              onSubmit={(e) => {
                e.preventDefault();
                const form = e.currentTarget;
                void act(`${u.name} has a new password.`, "PUT", `users/${u.id}/password`, { password: new FormData(form).get("password") }).then(() => form.reset());
              }}
            >
              <NewPassword label={`New password for ${u.name}`} />
              <button className="key">Set</button>
            </form>
            <footer>
              <button
                className="key danger"
                onClick={() => {
                  setDoomed(doomed === u.id ? null : u.id);
                  if (doomed === u.id) void act(`The account of ${u.name} is gone.`, "DELETE", `users/${u.id}`);
                }}
              >
                {doomed === u.id ? `Really delete ${u.name}?` : "Delete account"}
              </button>
              <button className="key" onClick={() => act("", "PUT", `users/${u.id}`, { permissions: u.permissions, blocked: !u.blocked })}>
                {u.blocked ? "Unblock" : "Block"}
              </button>
            </footer>
          </details>
        ))}
        <details name="people">
          <summary>
            <b>Add someone</b>
          </summary>
          <form onSubmit={add.onSubmit}>
            <div className="pair">
              <Field label="Name" name="name" maxLength={40} autoComplete="off" />
              <NewPassword label="First password" />
            </div>
            <Permissions value={fresh} onChange={setFresh} />
            <footer>
              <button className="key primary" disabled={add.busy}>
                Add account
              </button>
            </footer>
          </form>
        </details>
      </div>
      {(error || add.error) && <p role="alert">{error || add.error}</p>}
      <p role="status">{done}</p>
    </Sheet>
  );
}

const when = new Intl.DateTimeFormat("en-GB", { timeZone: "Europe/Amsterdam", weekday: "short", day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" });

export function Activity({ close }: { close: () => void }) {
  const [lines, setLines] = useState<{ id: number; at: number; who: string; what: string }[]>([]);
  const [error, setError] = useState("");
  useEffect(() => void call<typeof lines>("GET", "activity").then(setLines, (e: Error) => setError(e.message)), []);
  return (
    <Sheet title="Activity" text="The last 200 changes. Older than 90 days is removed." wide close={close}>
      {error && <p role="alert">{error}</p>}
      <ol className="activity">
        {lines.map((l) => (
          <li key={l.id}>
            <time dateTime={new Date(l.at).toISOString()}>{when.format(l.at)}</time>
            <span>
              <b>{l.who}</b> {l.what}
            </span>
          </li>
        ))}
      </ol>
    </Sheet>
  );
}
