import { expect, test } from "@playwright/test";

const startedAt = "2026-03-26T14:00:00Z";
const incident = {
  id: 8, workspaceId: 2, workspace: "Driftsteam", title: "LUP-login", severity: 2, version: 3,
  affected: ["login.example"], impactCount: 2, startedAt, owner: "Daniel", ownerId: 11,
  requested: true, handoverTo: 10, handover: "Sofie", canEdit: true, ready: false,
  entries: [{ id: 1, createdAt: startedAt, message: "Tilknyttet Auth", isPublic: false }],
  impacts: [
    { id: 1, label:"auth.example", pathId: 1, monitorId: 1, startedAt, recoveredAt:"2026-03-26T14:05:00Z" },
    { id: 2, label:"login.example", pathId: 2, monitorId: 2, startedAt },
  ],
  cause: "", prevention: "",
};

async function fixture(page) {
  const personal = { id:1, name:"Personligt", personal:true, role:"owner" };
  const team = { id:2, name:"Driftsteam", personal:false, role:"operator", canPublish:true };
  const state = {
    user:{ id:10, name:"Sofie", workspaceId:1, workspaces:[personal,team] },
    issue:structuredClone(incident), requests:[],
  };
  const people = { 10:"Sofie", 11:"Daniel" };
  await page.addInitScript(() => {
    sessionStorage.setItem("uptime.access","fixture-access");
    sessionStorage.setItem("uptime.refresh","fixture-refresh");
  });
  await page.route("**/api/**", async route => {
    const req = route.request();
    const url = new URL(req.url());
    const path = url.pathname.substring(4);
    const id = Number(req.headers()["x-workspace-id"]);
    const body = req.postDataJSON();
    state.requests.push({ path, id, body, search:url.search, method:req.method() });
    const ok = json => route.fulfill({ json });
    if (path === "/me") return ok(state.user);
    if (path === "/operations/overview") {
      const current = id === 2 ? [state.issue] : [];
      return ok({ alerts:current, inbox:[state.issue], transfers:[], cases:current, inboxCount:1 });
    }
    if (path === "/operations/cases/8" && id === 2) {
      if (body?.action === "accept") {
        Object.assign(state.issue,{ ownerId:10, owner:"Sofie", handoverTo:null, requested:false, version:4 });
        return route.fulfill({ status:204 });
      }
      return ok({ issue:state.issue, people, deliveries:[] });
    }
    if (path === "/operations/maintenance")
      return ok({ windows:[], monitors:[{id:2,name:"login.example"}] });
    if (path === "/operations/duty")
      return ok({ people, plan:{ timeZone:"Europe/Copenhagen", anchor:"2026-01-05", start:"08:00:00",
        end:"08:00:00", severity:2, days:[1,2], rotationDays:7, rotation:[10], steps:[],
        overrides:[], dependencies:[] }, settingsVersion:4, primary:10,
        week:[{ instant:startedAt, member:10 }], results:[], tests:[], monitors:[], devices:0 });
    return route.fulfill({ status:404 });
  });
  await page.setViewportSize({ width:360, height:800 });
  return state;
}

const noOverflow = async page => {
  const main = page.locator("main");
  await expect(main).toHaveJSProperty("scrollWidth", await main.evaluate(e => e.clientWidth));
};

test("Indbakken åbner en anden vagt, viser restfejl og bevarer udgivelseskladden ved ændrede rettigheder", async ({page}) => {
  const state = await fixture(page);
  await page.goto("/inbox?filter=handover");
  const link = page.getByRole("link",{ name:"LUP-login" });
  await expect(link).toBeVisible();
  await noOverflow(page);
  await link.click();
  await expect(page.getByText("Delvist genoprettet")).toBeVisible();
  await expect(page.getByText("Ansvarlig · Daniel")).toBeVisible();
  await noOverflow(page);
  await page.getByRole("button",{ name:"Offentlig besked", exact:true }).click();
  const draft = page.getByPlaceholder("Hvad skal brugerne vide?");
  await draft.fill("Tjenesten svarer igen om lidt.");
  state.user.workspaces[1].canPublish = false;
  await page.evaluate(() => window.dispatchEvent(new Event("uptime:permissions")));
  await expect(page.getByText(/Din kladde er bevaret/)).toBeVisible();
  await expect(draft).toHaveValue("Tjenesten svarer igen om lidt.");
  await expect(page.getByRole("button",{ name:"Offentliggør og send" })).toBeDisabled();
  await page.getByRole("button",{ name:"Tilbage", exact:true }).click();
  await expect(page).toHaveURL(/inbox\?filter=handover/);
  await expect(link).toBeFocused();
  expect(state.requests.filter(r => r.path === "/operations/cases/8").every(r => r.id === 2)).toBe(true);
  expect(state.requests.filter(r => r.path === "/operations/overview").at(-1).id).toBe(1);
  expect(state.requests.some(r => r.path === "/workspaces/select")).toBe(false);
});

test("En overdragelse i indbakken accepteres i det rigtige arbejdsområde", async ({page}) => {
  const state = await fixture(page);
  await page.goto("/inbox");
  await page.getByRole("button",{ name:"Overtag ansvar" }).click();
  await expect(page.getByText(/Sofie er ansvarlig/)).toBeVisible();
  await expect(page.getByRole("link",{name:"Åbn sagen"})).toBeVisible();
  const action = state.requests.find(r => r.method === "POST");
  expect(action).toMatchObject({ id:2, path:"/operations/cases/8", body:{ action:"accept", version:3 } });
});

test("Prøvetid beholder vagteditering og sender ingen alarmer", async ({page}) => {
  const state = await fixture(page);
  await page.goto("/on-call");
  const days = page.getByLabel("Dage pr. vagt");
  await days.fill("14");
  await page.getByLabel(/Prøvetid/).fill("2027-03-28T08:30");
  await page.getByRole("button",{name:"Afprøv gemte regler"}).click();
  await expect.poll(() => state.requests.some(r => r.search.includes("2027-03-28T06"))).toBeTruthy();
  await expect(days).toHaveValue("14");
  await noOverflow(page);
  expect(state.requests.every(r => r.method === "GET")).toBe(true);
});

test("Vedligeholdelse afviser en ugyldig lokal sommertid og bruger UTC i API", async ({page}) => {
  const state = await fixture(page);
  await page.goto("/maintenance");
  await page.getByLabel("Offentlig titel").fill("Opdatering af login");
  await page.getByLabel("login.example").check();
  await page.getByLabel("Start",{ exact:true }).fill("2027-03-28T02:05");
  await page.getByLabel("Slut",{ exact:true }).fill("2027-03-28T05:10");
  const save = page.getByRole("button",{name:"Planlæg og orientér"});
  await save.click();
  await expect(page.getByRole("alert")).toContainText("Kontrollér sommertid");
  expect(state.requests.every(r => r.method === "GET")).toBe(true);
  await page.getByLabel("Start",{ exact:true }).fill("2027-03-28T03:05");
  await save.click();
  await expect(page.getByText("Vedligeholdelsen er planlagt.")).toBeVisible();
  expect(state.requests.find(r => r.method === "POST").body).toMatchObject({
    startsAt:"2027-03-28T01:05:00.000Z", endsAt:"2027-03-28T03:10:00.000Z", monitorIds:[2],
  });
  await noOverflow(page);
});
