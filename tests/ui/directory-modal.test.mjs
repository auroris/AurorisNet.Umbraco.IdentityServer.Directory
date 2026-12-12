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
