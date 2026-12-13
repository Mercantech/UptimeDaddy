import { expect, test } from "@playwright/test";

const workspace = { id: 2, name: "Driftsteam", role: "owner", personal: false, canPublish: true };
const personal = { id: 1, name: "Personligt", role: "owner", personal: true, canPublish: true };
const profile = {
  id: 10, name: "Testbruger", email: "test@example.invalid", workspaceId: 2,
  workspaces: [personal, workspace, { id:3, name:"Læs kun", role:"viewer", personal:false }],
};
const alert = { id:42, workspaceId:2, workspace:"Driftsteam", title:"Login svarer ikke", severity:2,
  affected:["login.example"], impactCount:1, startedAt:new Date(Date.now() - 8 * 60000).toISOString(),
  owner:"Daniel", canEdit:true, ready:false };
const measurement = { statusCode:503, totalTimeMs:231, dnsLookupMs:5, connectMs:15, tlsHandshakeMs:26,
  timeToFirstByteMs:181, succeeded:false, errorReason:"HTTP 503", createdAt:"2026-01-02T03:04:05Z" };
const monitors = ["login.example", "lup.example", "app.example", "api.example"].map((baseUrl, i) => {
  const rollup = {
    totalChecks:1440, isUp:i!==0, segments:Array.from({ length:24 }, (_, j) => i>0 || j<23),
    latestTotalTimeMs: i ? i*13+86 : 231, uptimePercent: i ? 100 : 97.92,
    adjustedUptimePercent: i ? 100 : 99.28, coveragePercent: 100, downtimeSeconds:i ? 0 : 1800,
  };
  return { id:i+1, baseUrl, intervalTime:60, rollup, paths:[{ id:i+11, path:"/health", checkType:"http", ...rollup,
    latestMeasurement:i ? { ...measurement, statusCode:200, succeeded:true, errorReason:null } : measurement }] };
});

async function setup(page, loggedIn = true) {
  const state = { me: structuredClone(profile), calls: [], broken:false,
    board:{id:5, name:"test", profile:{groups:{}}, items:[], isPublished:false} };
  if (loggedIn) await page.addInitScript(() => {
    if (location.origin.startsWith("http://127.0.0.1") && !sessionStorage.getItem("test.initialized")) {
      sessionStorage.setItem("uptime.access", "test-access");
      sessionStorage.setItem("uptime.refresh", "test-refresh");
      sessionStorage.setItem("test.initialized", "yes");
    }
  });
  await page.route("**/api/**", async route => {
    const req = route.request();
    const url = new URL(req.url());
    const path = url.pathname.substring(4);
    const id = Number(req.headers()["x-workspace-id"]);
    const body = req.postDataJSON();
    state.calls.push({ path, id, body, search:url.search, auth:req.headers().authorization });
    const ok = json => route.fulfill({ json });
    if (path === "/me") return ok(state.me);
    if (path === "/migration/begin") return ok({ ticket:"legacy-link", email:"old@example.invalid" });
    if (path === "/migration/confirm") return ok({ status:"approved" });
    if (path === "/migration/request") {
      state.me.pendingMigration = true;
      state.me.migrationStatus = "pending";
      return ok({ status:"pending" });
    }
    if (path === "/transfers/preview") return ok({dependencies:[{monitorId:2,dependsOn:1}],incidents:[{id:42,monitorIds:[1,2]}]});
    if (path === "/transfers" && req.method() === "POST") return ok({status:"pending"});
    if (path === "/dashboard-boards") return ok([state.board]);
    if (path === "/dashboard-boards/5") {
      if (req.method() === "PUT") state.board = { ...state.board, ...body };
      return ok(state.board);
    }
    if (path === "/Monitors/mine") return ok(monitors);
    if (path === "/public/boards/TEST" && req.method() === "GET") return ok({
      name:state.board.name, title:state.board.profile.title, status:"down",
      items:state.board.items.map(i => ({
        ...i, group:state.board.profile.groups[i.monitorId], status:"down", rollup:monitors[0].rollup,
      })),
    });
    if (path === "/workspaces/select") { state.me.workspaceId = body.workspaceId; return ok({}); }
    if (path === "/workspaces/members") return ok([{ id:10, role:"owner", name:"Testbruger" }, { id:11, role:"viewer", name:"Kollega" }]);
    if (path === "/workspaces/invitations") return ok({token:"example-link"});
    if (path === "/Monitors/dashboard") {
      if (state.broken) return route.fulfill({status:503, json:{message:"Testfejl"}});
      return ok(id === 1 ? [] : monitors);
    }
    if (path === "/Monitors/1") return ok(monitors[0]);
    if (path === "/Measurements/path/11") return ok([measurement]);
    if (path === "/operations/overview") return ok(id === 2 ? {
      alerts:[alert], inbox:[alert], cases:[alert], inboxCount:1, onCall:"Daniel",
    } : {});
    if (path === "/email/notifications") return ok({enabled:true,configured:true});
    if (path === "/discord/integration") return ok({ enabled:true, guildId:"1234", defaultChannelId:"5678" });
    return ok([]);
  });
  return state;
}

async function expectMascot(locator) {
  await expect(locator).toBeVisible();
  await locator.locator("img").evaluate(img => img.decode());
}

for (const width of [390, 1440]) {
  test("Maskot og login i " + width + " px", async ({ page }, testInfo) => {
    await setup(page, false);
    await page.setViewportSize({ width, height:844 });
    await page.goto("/login");
    const king = page.locator(".ud-login-art .ud-daddy-king");
    await expectMascot(king);
    await expectMascot(page.locator(".ud-login-art .ud-daddy-wordmark"));
    expect((await king.boundingBox()).width).toBeGreaterThan(width > 760 ? 300 : 175);
    await expect(page.getByRole("button", { name:"Log ind med Mercantec" })).toBeInViewport({ ratio:1 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(width);
    await page.screenshot({path:testInfo.outputPath("login.png"), fullPage:true});
  });
}

test("En eksisterende push-worker får nyt ikon uden at tilmelde enheden igen", async ({page}) => {
  const state = await setup(page);
  await page.goto("/");
  await expect(page.getByText("3 af 4")).toBeVisible();
  expect(await page.evaluate(async () => (await navigator.serviceWorker.getRegistrations()).length)).toBe(0);
  await page.evaluate(async () => {
    await navigator.serviceWorker.register("/uptime-push.js");
    await navigator.serviceWorker.ready;
  });
  await page.reload();
  await expect.poll(() => page.evaluate(async () =>
    (await navigator.serviceWorker.getRegistration("/"))?.active?.scriptURL
  )).toMatch(/\/uptime-push\.js\?v=[0-9a-f]{12}$/);
  expect(await page.evaluate(async () => (await navigator.serviceWorker.getRegistrations()).length)).toBe(1);
  expect(state.calls.some(call => call.path === "/operations/device")).toBe(false);
});

test("Maskotten hjælper i indstillinger og præsenterer holdet på mobil", async ({page}, testInfo) => {
  await setup(page);
  await page.setViewportSize({width:360, height:800});
  for (const [path, selector] of [["settings","#konto .ud-daddy"], ["developers",".developers-intro .ud-daddy"]]) {
    await page.goto("/" + path);
    await expectMascot(page.locator(selector));
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
    await page.screenshot({path:testInfo.outputPath(path + ".png")});
  }
});

test("Holdet har fire GitHub-links, Daniels designkredit og den oprindelige videohilsen", async ({ page }) => {
  await setup(page);
  await page.goto("/developers");
  const people = [["Daniel","Danielsteenberg-bot"], ["Kevin","KevinNielsen00"], ["Kim","krixzy"], ["Mathias","MAGS-GH"]];
  const team = page.getByRole("list", { name:"Holdet bag UptimeDaddy" });
  const video = page.getByRole("link", { name:"Skud ud til udviklerne" });
  await expect(video).toHaveAttribute("href", "https://youtu.be/Hbqz2iEZN10?t=248");
  await expect(video).toHaveAttribute("target", "_blank");
  await expect(team.getByRole("listitem")).toHaveCount(4);
  await expect(team.getByRole("link", {name:/på GitHub/})).toHaveCount(4);
  const caption = page.locator(".credits-mascot figcaption");
  await expect(caption).toHaveText("UptimeDaddy-figuren er skabt af Daniel");
  await expect(caption.getByRole("link", { name:"Daniel" })).toHaveAttribute("href", "/developers/daniel");
  await expect(team.getByText("Visuelt design og frontend")).toBeVisible();
  for (const [name, github] of people) {
    const slug = name.toLowerCase();
    const profile = team.getByRole("link", { name, exact:true });
    await expect(profile).toHaveAttribute("href", "/developers/" + slug);
    const source = page.getByRole("link", { name:name + " på GitHub" });
    await expect(source).toHaveAttribute("href", "https://github.com/" + github);
    await source.click({ trial:true });
    await profile.focus();
    await page.keyboard.press("Enter");
    await expect(page.getByRole("heading", { level:1, name })).toBeFocused();
    await expect(page.locator(".developer-note")).toContainText("Tak");
    await expect(source).toHaveAttribute("href", "https://github.com/" + github);
    if (slug === "daniel") await expect(page.locator(".developer-profile")).toContainText("Daniel skabte UptimeDaddy-figuren");
    await page.getByRole("link", { name:"Tilbage til holdet" }).click();
    await expect(profile).toBeFocused();
  }
});

test("Udviklernes illustrationer og bidrag kan åbnes på en smal skærm", async ({page}) => {
  await setup(page);
  await page.setViewportSize({width:320, height:710});
  await page.emulateMedia({ colorScheme:"dark", reducedMotion:"reduce" });
  await page.goto("/developers");
  const illustrations = page.locator(".credits-team .credits-art");
  await expect(illustrations).toHaveCount(4);
  await illustrations.first().evaluate(async el => {
    const image = new Image();
    image.src = getComputedStyle(el.firstElementChild).backgroundImage.split('"')[1];
    await image.decode();
  });
  // The profile link covers its entire card, including the illustration on the left.
  const card = page.getByRole("listitem").filter({has:page.getByRole("link", {name:"Mathias"})});
  await card.click({position:{x:45, y:74}});
  await expect(page.getByRole("heading", { name:"Videreudvikling efter H5" })).toBeVisible();
  await page.getByText("Driftsoverblik", {exact:true}).click();
  await expect(page.locator("details[open]")).toContainText("React");
  await page.getByRole("link", {name:"Mød Daniel"}).click();
  await expect(page.getByRole("heading", {level:1, name:"Daniel"})).toBeFocused();
  await expect(page.locator("details[open]")).toHaveCount(0);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(320);
});

test("H5-historien kan bladres begge veje og beholder sit kapitel under et tjek", async ({ page }) => {
  const state = await setup(page);
  await page.setViewportSize({width:360,height:800});
  await page.goto("/developers");
  const story = page.getByRole("region", {name:"Historien om UptimeDaddy"});
  const prev = story.getByRole("button", {name:"Forrige kapitel"});
  const next = story.getByRole("button", {name:"Næste kapitel"});
  await expect(story).toContainText("16. april 2026");
  await prev.click();
  await expect(story).toContainText("Mathias");
  await next.click();
  await next.press("Enter");
  await expect(story).toContainText("100 brugere, ét tjek");
  await expect(story).toContainText("side 42");

  const demo = page.getByRole("region", {name:"Følg et tjek"});
  await demo.getByRole("button",{name:"Måling"}).click();
  await expect(demo).toContainText("I alt 148 ms");
  await demo.getByRole("button",{name:/Nedbrud/}).click();
  await expect(demo).toContainText("I alt 275 ms");
  await demo.getByRole("button",{name:"Status"}).click();
  await expect(demo).toContainText("Discord-alarm");
  await demo.getByRole("button",{name:/I drift/}).click();
  await expect(demo).toContainText("Ingen alarm");
  await expect(story).toContainText("side 42");
  expect(state.calls.filter(call => call.body != null)).toEqual([]);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBe(360);
});

test("Et eksempel kan afspilles og sættes på pause uden at sende et tjek", async ({ page }) => {
  await setup(page);
  await page.clock.install();
  await page.goto("/developers");
  const demo = page.getByRole("region", {name:"Følg et tjek"});
  const current = demo.locator('[aria-current="step"]');
  await demo.getByRole("button",{name:"Afspil tjek"}).click();
  await page.clock.fastForward(5200);
  await expect(current).toHaveText("API");
  await demo.getByRole("button",{name:"Pause"}).click();
  await page.clock.fastForward(7000);
  await expect(current).toHaveText("API");
  await demo.getByRole("button",{name:"Fortsæt"}).click();
  for (const label of ["Måling", "Historik", "Status"]) {
    await page.clock.fastForward(5200);
    await expect(current).toHaveText(label);
  }
  await demo.getByRole("button",{name:"Afspil igen"}).click();
  await expect(current).toHaveText("Monitor");
  await demo.getByRole("button",{name:"Historik"}).click();
  await expect(demo.getByRole("button",{name:"Fortsæt"})).toBeVisible();
});

test("Udviklerprofilerne viser H5 og nutid og linker til alle de andre", async ({ page }) => {
  await setup(page);
  await page.goto("/developers/kevin");
  await expect(page.getByRole("heading",{name:"Fra API til database"})).toBeVisible();
  const part = page.locator("details").first();
  await part.locator("summary").click();
  await expect(part.getByText("På platformen i dag")).toBeVisible();
  await expect(part.getByText("I H5-projektet")).toBeVisible();
  const others = page.getByRole("navigation", {name:"Mød resten af holdet"});
  await expect(others.getByRole("link")).toHaveCount(3);
  await others.getByRole("link",{name:/Daniel/}).click();
  await expect(page.getByRole("heading",{name:"Daniel",level:1})).toBeFocused();
  await expect(page.getByRole("heading",{name:"Figuren og det visuelle udtryk"})).toBeVisible();
  await expect(page.locator("details[open]")).toHaveCount(0);
});

test("Maskotten viser kun grønt lys med friske målinger og ingen alarmer", async ({ page }, testInfo) => {
  await setup(page);
  let rows = monitors.slice(1);
  await page.route("**/api/Monitors/dashboard**", route => rows ? route.fulfill({ json:rows }) : route.fulfill({status:503, json:{message:"Testfejl"}}));
  await page.route("**/api/operations/overview**", route => route.fulfill({ json:{alerts:[],cases:[],inbox:[]} }));
  await page.goto("/");
  await expect(page.getByText("Alle tjenester i drift")).toBeVisible();
  await expectMascot(page.locator(".ud-watch .ud-daddy"));
  await page.screenshot({path:testInfo.outputPath("i-drift.png"), fullPage:true});
  const refresh = page.getByRole("button", { name:"Opdatér" });
  rows = null;
  await refresh.click();
  await expect(page.getByText(/Viser senest kendte data/)).toBeVisible();
  await expect(page.getByText("Alle tjenester i drift")).toHaveCount(0);
  rows = [{ ...monitors[1], rollup:{ ...monitors[1].rollup, isUp:null } }];
  await refresh.click();
  await expect(page.getByText("Jeg mangler målinger")).toBeVisible();
  rows = [];
  await refresh.click();
  await expectMascot(page.locator(".ud-empty .ud-daddy-desk"));
  await page.screenshot({path:testInfo.outputPath("opstart.png"), fullPage:true});
});

for (const width of [360,390,768,1440]) {
  test("Overblik, status og mobilnavigation i " + width + " px", async ({ page }, testInfo) => {
    await setup(page);
    await page.setViewportSize({ width, height:820 });
    await page.goto("/");
    await expect(page.getByText("3 af 4")).toBeVisible();
    await expect(page.getByText("Login svarer ikke")).toBeVisible();
    await expectMascot(page.locator(".op-lead .ud-daddy"));
    await expectMascot(page.locator(".ud-logo .ud-daddy"));
    await expect(page.getByText("Alle tjenester i drift")).toHaveCount(0);
    await expect(page.getByText("Nede", { exact:true })).toBeVisible();
    await expect(page.getByText("97,92 %", { exact:true })).toBeVisible();
    await page.screenshot({path:testInfo.outputPath("overblik.png"), fullPage:true});
    if (width > 880) await expect(page.getByText("99,28 %", { exact:true })).toBeVisible();
    const last = page.getByRole("link", { name:/api.example/ });
    await last.scrollIntoViewIfNeeded();
    const rect = await last.boundingBox();
    if (width <= 880) {
      const nav = await page.getByRole("navigation", { name:"I arbejdsområdet" }).boundingBox();
      expect(rect.y + rect.height).toBeLessThanOrEqual(nav.y);
      await page.getByRole("button", { name:"Flere sider" }).click();
      await page.keyboard.press("Escape");
      await expect(page.getByRole("button", { name:"Flere sider" })).toBeFocused();
    } else {
      await page.getByRole("button", { name:"Klap menuen sammen" }).click();
      await expect(page.getByRole("button", { name:"Fold menuen ud" })).toBeVisible();
      await expectMascot(page.locator(".ud-logo .ud-daddy"));
    }
    await page.getByRole("link", { name:"Monitorer", exact:true }).click();
    await expect(page.getByRole("button", { name:"Ny monitor" })).toBeVisible();
    await expect(page.locator("main")).toHaveJSProperty("scrollWidth", await page.locator("main").evaluate(e => e.clientWidth));
  });
}

test("Filtre, målehistorik og tab af forbindelse bevarer sidste visning", async ({ page }) => {
  const fixture = await setup(page);
  await page.goto("/monitors");
  const search = page.getByRole("searchbox");
  await search.fill("login");
  await page.getByRole("button", { name:"7 dage" }).click();
  const row = page.getByRole("link", {name:/login.example/});
  await expect(row).toBeVisible();
  await expect.poll(() => fixture.calls.some(c => c.search.includes("hours=168") && c.id === 2)).toBe(true);
  await row.click();
  await expect(page.getByText("Svartid i millisekunder")).toBeVisible();
  await page.goBack();
  await expect(search).toHaveValue("login");
  await expect(row).toBeVisible();
  fixture.broken = true;
  await page.getByRole("button", { name:"Opdatér" }).click();
  await expect(page.getByText(/Viser senest kendte data/)).toBeVisible();
  await expect(row).toBeVisible();
  await expect(search).toHaveValue("login");
});

test("Arbejdskontekst, læseadgang og bortfald af medlemskab", async ({ page }) => {
  const fixture = await setup(page);
  await page.goto("/monitors");
  const selector = page.getByRole("combobox", { name:"Arbejdsområde", exact:true });
  await selector.selectOption("3");
  await expect(page.getByText("3 af 4")).toBeVisible();
  await page.getByRole("link", { name:"Monitorer", exact:true }).click();
  await expect(page.getByRole("button", { name:"Ny monitor" })).toHaveCount(0);
  expect(fixture.calls.some(c => c.path === "/Monitors/dashboard" && c.id === 3)).toBeTruthy();
  fixture.me.workspaceId = 1;
  fixture.me.workspaces = [personal];
  await page.evaluate(() => window.dispatchEvent(new Event("uptime:permissions")));
  await expect(page.getByText("Ingen monitorer endnu")).toBeVisible();
  await expect(page.getByText(/ikke længere adgang/)).toBeVisible();
  await expect(page.getByText("login.example")).toHaveCount(0);
});

test("Invitationsrettigheder og kopi af invitationslink", async ({ page }) => {
  const fixture = await setup(page);
  await page.goto("/workspace");
  await page.getByRole("combobox", {name:"Rolle", exact:true}).selectOption("operator");
  await page.getByLabel("Må udgive status").check();
  await page.getByRole("button", { name:"Opret invitation" }).click();
  await expect(page.getByLabel("Invitationslink")).toHaveValue(/\/join\/example-link$/);
  expect(fixture.calls.find(c => c.path === "/workspaces/invitations").body).toEqual({ role:"operator", canPublish:true });
});

async function loginStub(page, auth, invalid = false) {
  await page.route("https://auth.example.invalid/oauth/authorize**", async route => {
    const params = new URL(route.request().url()).searchParams;
    auth.challenge = params.get("code_challenge");
    auth.method = params.get("code_challenge_method");
    const target = new URL(params.get("redirect_uri"));
    target.searchParams.set("code", "test-code");
    target.searchParams.set("state", invalid ? "mismatch" : params.get("state"));
    await route.fulfill({status:302, headers:{location:target.href}});
  });
  await page.route("https://auth.example.invalid/oauth/token", async route => {
    const params = new URLSearchParams(route.request().postData());
    auth.grants.push(params.get("grant_type"));
    auth.verifier = params.get("code_verifier");
    await route.fulfill({ headers:{"access-control-allow-origin":"*"}, json:{access_token:"new-access", refresh_token:"new-refresh"} });
  });
}

test("Gammel session kobles først efter bekræftelse og vender tilbage til bogmærket", async ({ page }) => {
  const fixture = await setup(page, false);
  const auth = {grants:[]};
  await loginStub(page, auth);
  await page.addInitScript(() => { if (location.pathname === "/monitors") localStorage.setItem("accessToken", "legacy"); });
  await page.goto("/monitors?hours=168");
  await page.getByRole("button", { name:"Tilknyt Mercantec-konto" }).click();
  await expect(page.getByText("old@example.invalid")).toBeVisible();
  expect(fixture.calls.map(c => c.path)).toEqual(["/migration/begin"]);
  expect(fixture.calls[0].auth).toBe("Bearer legacy");
  expect(auth.method).toBe("S256");
  expect(auth.verifier).toBeTruthy();
  expect(auth.challenge).not.toBe(auth.verifier);
  await page.getByRole("button", { name:"Bekræft tilknytning" }).click();
  await expect(page.getByRole("heading", { name:"Monitorer" })).toBeVisible();
  await expect(page).toHaveURL(/\/monitors\?hours=168$/);
  expect(fixture.calls[1]).toMatchObject({path:"/migration/confirm",body:{ticket:"legacy-link"},auth:"Bearer new-access"});
  expect(await page.evaluate(() => localStorage.getItem("accessToken"))).toBeNull();
  await page.getByRole("button", {name:"Log ud",exact:true}).click();
  await expect(page.getByRole("heading", {name:"Log ind"})).toBeVisible();
  expect(await page.evaluate(() => sessionStorage.getItem("uptime.refresh"))).toBeNull();
});

test("Forkert state afvises inden udveksling af kode", async ({ page }) => {
  await setup(page, false);
  const auth = {grants:[]};
  await loginStub(page, auth, true);
  await page.goto("/login");
  await page.getByRole("button", {name:"Log ind med Mercantec"}).click();
  await expect(page.getByRole("alert")).toContainText("kunne ikke bekræftes");
  expect(auth.grants).toEqual([]);
});

test("Samtidige udløbne kald bruger én roteret session", async ({ page }) => {
  await setup(page);
  const auth = {grants:[]};
  await loginStub(page, auth);
  await page.route(/\/api\/(Monitors\/dashboard|operations\/overview)/, async route => {
    if (route.request().headers().authorization === "Bearer test-access") return route.fulfill({status:401});
    return route.fallback();
  });
  await page.goto("/");
  await expect(page.getByText("3 af 4")).toBeVisible();
  await expect(page.getByText("Login svarer ikke")).toBeVisible();
  expect(auth.grants).toEqual(["refresh_token"]);
  expect(await page.evaluate(() => sessionStorage.getItem("uptime.refresh"))).toBe("new-refresh");
});

test("En monitorkladde og tastaturfokus overlever opdatering", async ({ page }, testInfo) => {
  const fixture = await setup(page);
  await page.setViewportSize({width:360,height:800});
  await page.goto("/monitors");
  await page.getByRole("button", { name:"Ny monitor" }).click();
  const editor = page.getByRole("dialog");
  const address = editor.getByLabel("Domæne eller adresse");
  await address.fill("klasse.example");
  const before = fixture.calls.length;
  await page.evaluate(() => document.dispatchEvent(new Event("visibilitychange")));
  await expect.poll(() => fixture.calls.slice(before).some(c => c.path === "/Monitors/dashboard")).toBeTruthy();
  await expect(address).toHaveValue("klasse.example");
  await expect(address).toBeFocused();
  await page.screenshot({path:testInfo.outputPath("editor.png")});
  await expect(editor).toHaveJSProperty("scrollWidth",await editor.evaluate(e=>e.clientWidth));
  page.once("dialog", dialog => dialog.accept());
  await page.keyboard.press("Escape");
  await expect(editor).toHaveCount(0);
});

test("Manuel anmodning afventer godkendelse", async ({page}) => {
  const fixture = await setup(page);
  await page.goto("/settings");
  await page.getByLabel("Tidligere e-mailadresse").fill("old@example.invalid");
  await page.getByRole("button", {name:"Anmod om tilknytning"}).click();
  await expect(page.getByText("Din anmodning afventer godkendelse.")).toBeVisible();
  expect(fixture.calls.find(c => c.path === "/migration/request").body.email).toBe("old@example.invalid");
  await expect(page.getByRole("heading", { name:"Konti til godkendelse" })).toHaveCount(0);
});

test("Statusside tilpasses, forhåndsvises og deles som iframe", async ({page},testInfo) => {
  const fixture = await setup(page);
  await page.goto("/dashboard-builder");
  await page.getByRole("combobox",{name:"Vælg statusside"}).selectOption("5");
  await page.getByLabel("Titel",{exact:true}).fill("Eksempel – drift");
  await page.getByRole("checkbox",{name:"login.example"}).check();
  await page.getByLabel("Offentligt navn").fill("Login");
  await page.getByLabel("Gruppe").fill("Fælles tjenester");
  await page.getByRole("button",{name:"Forhåndsvisning"}).click();
  const preview = page.getByRole("dialog");
  await preview.getByRole("button",{name:"Mobil",exact:true}).click();
  await expect(preview.getByText("Fælles tjenester")).toBeVisible();
  await expect(preview.getByText("Login",{exact:true})).toBeVisible();
  await expect(preview.getByText("login.example")).toHaveCount(0);
  await page.screenshot({path:testInfo.outputPath("forhaandsvisning.png")});
  await page.keyboard.press("Escape");
  await page.getByLabel("Offentlig uden login").check();
  await page.getByRole("button",{name:"Gem og udgiv"}).click();
  await expect(page.getByText("Siden er udgivet.")).toBeVisible();
  expect(fixture.board.profile.groups[1]).toBe("Fælles tjenester");
  expect(fixture.board.items[0].displayLabel).toBe("Login");
  await page.getByText("Indlejring og kode").click();
  await expect(page.getByLabel("Indlejringskode")).toHaveValue(/\/b\/TEST/);
  const frame = page.frameLocator('iframe[title="Udgivet statusside"]');
  await expect(frame.getByRole("heading",{name:"Eksempel – drift"})).toBeVisible();
  await expect(frame.getByRole("navigation")).toHaveCount(0);
  expect(fixture.calls.find(c => c.path === "/public/boards/TEST").auth).toBeUndefined();
  await page.getByLabel("Offentlig uden login").uncheck();
  await page.getByRole("button",{name:"Afpublicér"}).click();
  await expect(page.getByText("Siden er gemt og er ikke offentlig.")).toBeVisible();
  await expect(page.getByLabel("Indlejringskode")).toHaveCount(0);
});

test("Offentlig status, målehul og tilmelding er anonyme også med aktiv session", async ({page},testInfo) => {
  const fixture = await setup(page);
  await page.route("**/api/public/boards/TEST?*", route => {
    const req = route.request();
    expect(req.headers().authorization).toBeUndefined();
    expect(req.headers()["x-workspace-id"]).toBeUndefined();
    return route.fulfill({ json:{
      name:"test", title:"Tjenestestatus", color:"#08785a", status:"down", updatedAt:new Date().toISOString(),
      items:[
        {monitorId:1, displayLabel:"Login", group:"Fælles tjenester", status:"down", rollup:monitors[0].rollup},
        {monitorId:2, displayLabel:"Kalender", group:"Fælles tjenester", status:"unknown",
          rollup:{ uptimePercent:null, adjustedUptimePercent:null, coveragePercent:0, segments:Array(24).fill(null) }},
      ],
      incidents:[{monitorIds:[1],entries:[{createdAt:new Date().toISOString(),message:"Vi undersøger login."}]}],
      subscriptionsEnabled:true,
    } });
  });
  await page.setViewportSize({width:390,height:844});
  await page.emulateMedia({ colorScheme:"dark" });
  await page.goto("/b/TEST");
  await expect(page.getByText("Vi undersøger login.")).toBeVisible();
  await expect(page.getByRole("navigation")).toHaveCount(0);
  await expect(page.getByText("100,00 %",{ exact:true })).not.toBeVisible();
  await page.screenshot({path:testInfo.outputPath("offentlig.png"),fullPage:true});
  await page.getByRole("combobox",{name:"Historik"}).selectOption("168");
  await expect(page.getByText(/seneste 7 dage/)).toBeVisible();
  await page.getByLabel("Din e-mail").fill("subscriber@example.invalid");
  await page.getByRole("button",{name:"Tilmeld"}).click();
  await expect(page.getByRole("status")).toContainText("Tjek din indbakke");
  expect(fixture.calls).toEqual([expect.objectContaining({
    path:"/public/boards/TEST/subscribe", body:{ email:"subscriber@example.invalid", monitorId:1 }, auth:undefined,
  })]);
});

test("Tilmelding og afmelding kræver aktivt valg efter åbning af link", async ({page}) => {
  const fixture = await setup(page,false);
  for (const [action, label] of [["confirm","Ja, send mig beskeder"],["unsubscribe","Ja, afmeld mig"]]) {
    await page.goto("/b/TEST#" + action + "=test-only");
    const button = page.getByRole("button",{name:label});
    await expect(button).toBeVisible();
    const path = "/public/boards/" + action;
    expect(fixture.calls.some(c=>c.path === path)).toBeFalsy();
    await button.click();
    await expect(page.getByRole("status")).toContainText("Du er nu");
    expect(fixture.calls.find(c=>c.path === path).body.token).toBe("test-only");
    await expect(page).toHaveURL(/\/b\/TEST$/);
  }
});

test("Kundetilpasset værtsnavn bruger by-domain uden autentificering", async ({page}) => {
  await page.route("**/api/public/boards/by-domain?*", route => route.fulfill({
    json:{status:"empty",title:"Driftsstatus",items:[]},
  }));
  await page.goto("http://status.localhost:5189/");
  await expect(page.getByText("Ingen overvågning")).toBeVisible();
  await expect(page.getByRole("navigation")).toHaveCount(0);
});

test("En invitation bevares gennem login og kræver et aktivt valg", async ({page}) => {
  const fixture = await setup(page,false);
  await loginStub(page,{grants:[]});
  await page.goto("/join/example-link");
  await page.getByRole("button",{name:"Log ind med Mercantec"}).click();
  await expect(page.getByRole("heading",{name:"Invitation til et arbejdsområde"})).toBeVisible();
  expect(fixture.calls.some(c => c.path === "/workspaces/join")).toBeFalsy();
  await page.getByRole("button",{name:"Acceptér invitation"}).click();
  await expect(page).toHaveURL(/\/workspace$/);
  expect(fixture.calls.find(c => c.path === "/workspaces/join")).toMatchObject({
    body:{token:"example-link"},auth:"Bearer new-access",
  });
});

test("Overdragelse viser afhængigheder og kræver et valg ved delte statussider", async ({page}) => {
  const fixture = await setup(page);
  fixture.board.items = [{monitorId:1},{monitorId:2}];
  await page.goto("/monitors/1");
  await page.getByRole("button",{name:"Flyt eller kopiér"}).click();
  const dialog = page.getByRole("dialog",{name:"Flyt eller kopiér"});
  await expect(dialog.getByText("lup.example afhænger af login.example.")).toBeVisible();
  await expect(dialog.getByText(/Sagen deles/)).toBeVisible();
  await expect(dialog.getByRole("checkbox",{name:/Fjern de valgte/})).toHaveAttribute("required","");
  await dialog.getByRole("checkbox",{name:"lup.example"}).check();
  await expect(dialog.getByText("Hele sagen følger med")).toBeVisible();
  await dialog.getByRole("button",{name:"Bekræft flytning"}).click();
  await expect(dialog.getByText(/Afventer accept/)).toBeVisible();
  expect(fixture.calls.find(x=>x.path==="/transfers" && x.body)?.body)
    .toMatchObject({targetId:1,monitorIds:[1,2],boardIds:[5],detachIds:[],copy:false});
});
