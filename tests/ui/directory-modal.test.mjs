import { strict as assert } from "node:assert";
import { registerHooks } from "node:module";
import { test } from "node:test";

// Keep the dialog's own event handlers and requests. Collect Lit bindings without loading the backoffice.
const backoffice = "data:text/javascript," + encodeURIComponent(`
    export class UmbModalBaseElement {
        getContext() {}
        updateValue(value) { this.value = value; }
        _submitModal() { this.submitted = true; }
    }
    export const UMB_AUTH_CONTEXT = {}, UmbTextStyles = {}, nothing = null, css = () => {}, umbFocus = () => {};
    export const repeat = (items, key, render) => items.map(render);
    export const html = (parts, ...values) => ({ parts, values });
`);
const hooks = registerHooks({
    resolve(specifier, context, next) {
        return specifier.startsWith("@umbraco-cms/backoffice/") ? { url: backoffice, shortCircuit: true } : next(specifier, context);
    },
});
globalThis.customElements = { define() {} };
const { default: Modal } = await import("../../src/wwwroot/App_Plugins/DirectoryAccounts/add-from-directory-modal.js");
hooks.deregister();
delete globalThis.customElements;

function bindings(dialog, name) {
    const result = [];
    function collect(template) {
        if (Array.isArray(template)) return template.forEach(collect);
        template?.values?.forEach((value, index) => {
            if (template.parts[index].endsWith(name + "=")) result.push(value);
            collect(value);
        });
    }
    collect(dialog.render());
    return result;
}

for (const [kind, types] of [["user", []], ["member", ["standard"]], ["member", ["standard", "guest"]]]) {
    test(`${kind} with ${types.length} member types keeps choices with their person`, async t => {
        const dialog = new Modal();
        dialog.data = { kind };
        dialog._query = "example";
        dialog._results = ["A", "B"].map(sid => ({ sid, userName: "example" + sid }));
        dialog._memberTypes = types.map(alias => ({ alias }));
        dialog._userGroups = dialog._memberGroups = [{ id: "group-id", name: "Readers" }];
        const choose = index => bindings(dialog, "@selected")[index]();
        const grant = () => bindings(dialog, "@change").forEach(change => change({ target: { checked: true, value: "guest" } }));
        const submit = () => bindings(dialog, "@click").at(-1).call(dialog);
        choose(0);
        grant();
        choose(1);
        assert.deepEqual([...dialog._groups], []);
        assert.equal(dialog._memberType, types.length === 1 ? "standard" : "");
        grant();
        bindings(dialog, "@deselected")[1]();
        assert.deepEqual([...dialog._groups], []);
        choose(1);
        grant();

        const requests = [];
        t.mock.method(globalThis, "fetch", async (_, options) => {
            requests.push(JSON.parse(options.body));
            return requests.length === 1 ? new Response(null, { status: 409 }) : Response.json({ key: "created" });
        });
        const pending = submit();
        assert.deepEqual(bindings(dialog, "?inert"), [true]);
        assert.deepEqual(bindings(dialog, "?disabled"), types.length > 1 ? [true, true, true] : [true, true]);
        choose(0);
        await submit();
        await pending;
        assert.equal(dialog._selected.sid, "B");
        assert.equal(requests.length, 1);
        assert.deepEqual([...dialog._groups], [kind === "user" ? "group-id" : "Readers"]);
        assert.equal(dialog._memberType, types.length > 1 ? "guest" : types[0] ?? "");
        await submit();
        assert.equal(dialog.submitted, true);
        assert.deepEqual(requests[1], requests[0]);
        assert.equal(requests[1].sid, "B");
    });
}

// A dialog whose search box can be typed in: the search runs after the dialog's delay, on timers the test moves.
function searching(t, kind = "user") {
    t.mock.timers.enable({ apis: ["setTimeout"] });
    const dialog = new Modal();
    dialog.data = { kind };
    const requests = [];
    t.mock.method(globalThis, "fetch", (url, options) => new Promise((resolve, reject) => requests.push({ url, options, resolve, reject })));
    const type = async query => {
        bindings(dialog, "@input")[0].call(dialog, { target: { value: query } });
        t.mock.timers.tick(300);
        await settled();
    };
    return { dialog, requests, type };
}

const settled = () => new Promise(resolve => setImmediate(resolve));
const found = (...sids) => Response.json({ results: sids.map(sid => ({ sid, userName: "example" + sid })), existing: {} });

test("a search asks this site for the kind of account with the backoffice token", async t => {
    for (const [kind, path] of [["user", "users"], ["member", "members"]]) {
        const { dialog, requests, type } = searching(t, kind);
        dialog.getContext = async () => ({ getLatestToken: async () => "test-token" });
        await type(" o'brien & co ");
        assert.equal(requests.length, 1);
        assert.ok(requests[0].url.endsWith(`/umbraco/management/api/v1/directory/${path}/search?query=o'brien%20%26%20co&take=20`), requests[0].url);
        assert.equal(requests[0].options.method, "GET");
        assert.equal(requests[0].options.headers.Authorization, "Bearer test-token");
        assert.equal(requests[0].options.body, undefined);
        t.mock.reset();
    }
});

test("a slow earlier search does not replace the results of a newer one", async t => {
    const { dialog, requests, type } = searching(t);
    await type("exam");
    await type("example");
    assert.equal(requests.length, 2);
    assert.equal(requests[0].options.signal.aborted, true);
    assert.equal(dialog._searching, true);

    requests[1].resolve(found("B"));
    await settled();
    assert.deepEqual(dialog._results.map(person => person.sid), ["B"]);
    assert.equal(dialog._searching, false);

    // The earlier answer arrives late, as it does from a server that does not notice the browser gave up.
    requests[0].resolve(found("A"));
    await settled();
    assert.deepEqual(dialog._results.map(person => person.sid), ["B"]);
    assert.equal(dialog._searchError, undefined);
    assert.equal(dialog._searching, false);
});

test("an abandoned search that fails says nothing", async t => {
    const { dialog, requests, type } = searching(t);
    await type("exam");
    await type("example");
    requests[0].reject(new DOMException("The search was abandoned.", "AbortError"));
    await settled();
    assert.equal(dialog._searchError, undefined);
    assert.equal(dialog._searching, true);
    requests[1].resolve(found("B"));
    await settled();
    assert.deepEqual(dialog._results.map(person => person.sid), ["B"]);
});

test("a search of under two characters asks nothing and clears what was found", async t => {
    const { dialog, requests, type } = searching(t);
    await type(" e ");
    assert.equal(requests.length, 0);

    await type("example");
    requests[0].resolve(found("A"));
    await settled();
    assert.equal(dialog._results.length, 1);

    // Typed again before the delay has passed, then shortened: neither search runs.
    bindings(dialog, "@input")[0].call(dialog, { target: { value: "examples" } });
    await type("e");
    assert.equal(requests.length, 1);
    assert.deepEqual([dialog._results, dialog._existing, dialog._searching, dialog._searchError], [[], {}, false, undefined]);
});

for (const [name, answer, message] of [
    ["an ended session", () => new Response(null, { status: 401 }), "Your session has ended. Sign in again, then try again."],
    ["a refusal without a reason", () => new Response(null, { status: 403 }), "You do not have access to do this."],
    ["a refusal with a reason", () => Response.json({ title: "Not allowed", detail: "You can only give a new user groups you belong to yourself." }, { status: 403 }),
        "You can only give a new user groups you belong to yourself."],
    ["a problem with a detail", () => Response.json({ title: "The directory is not reachable", detail: "The server is not operational." }, { status: 503 }),
        "The server is not operational."],
    ["a problem with a title only", () => Response.json({ title: "The directory refused the search" }, { status: 400 }), "The directory refused the search"],
    ["an error page", () => new Response("<html>Server Error</html>", { status: 500 }), "The request failed (500)."],
    ["a site that cannot be reached", () => { throw new TypeError("fetch failed"); }, "The site could not be reached. Check the connection and try again."],
]) {
    test(`${name} is shown in words, for a search and for a creation`, async t => {
        const { dialog, requests, type } = searching(t);
        dialog._userGroups = [{ id: "group-id", name: "Readers" }];
        await type("example");
        requests[0].resolve(found("A"));
        await settled();
        bindings(dialog, "@selected")[0]();
        bindings(dialog, "@change").forEach(change => change({ target: { checked: true } }));
        const fail = request => { try { request.resolve(answer()); } catch (error) { request.reject(error); } };

        // A search that fails shows the reason in place of the earlier results, and the person chosen stays chosen.
        await type("examples");
        fail(requests[1]);
        await settled();
        assert.equal(dialog._searchError, message);
        assert.deepEqual([dialog._results, dialog._searching, dialog._selected.sid], [[], false, "A"]);

        // A creation that fails shows the reason and keeps the choices for another try.
        const creation = bindings(dialog, "@click").at(-1).call(dialog);
        await settled();
        assert.deepEqual(JSON.parse(requests[2].options.body), { sid: "A", userGroupKeys: ["group-id"] });
        fail(requests[2]);
        await creation;
        assert.deepEqual([dialog._createState, dialog._createError, dialog.submitted], ["failed", message, undefined]);
        assert.deepEqual([dialog._selected.sid, [...dialog._groups]], ["A", ["group-id"]]);
    });
}
