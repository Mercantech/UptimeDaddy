import { expect, test } from "@playwright/test";

const board = {
  title: "Status for vores fælles tjenester",
  updatedAt: "2026-03-16T10:00:00Z",
  color: "#493c89",
  status: "up",
  items: [{
    monitorId: 7, displayLabel: "Beskeder", status: "up",
    rollup: { uptimePercent: 100, segments: Array(24).fill(true) },
  }],
};
const pixel = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";

test("Maskotten giver plads til kundens logo og farve", async ({ page }, testInfo) => {
  await page.route("**/api/public/boards/**", route => {
    const logo = route.request().url().includes("/KUNDE?") ? pixel : null;
    return route.fulfill({ json: { ...board, logo } });
  });
  for (const width of [320, 1280]) {
    await page.setViewportSize({ width, height: 800 });
    for (const custom of [false, true]) {
      await page.goto(custom ? "/b/KUNDE" : "/b/TEST");
      const mascot = page.locator(".public-status .pub-daddy");
      await expect(mascot).toHaveCount(1);
      const img = page.locator((custom ? "footer" : "header") + " .pub-daddy img");
      await expect(img).toBeVisible();
      await img.evaluate(image => image.decode());
      await expect(img).toHaveAttribute("alt", "");
      await expect(page.locator("header .pub-logo")).toHaveCount(custom ? 1 : 0);
      await expect(page.locator(".public-status")).toHaveCSS("border-top-color", "rgb(73, 60, 137)");
      await expect(page.getByRole("heading", { name: board.title })).toBeVisible();
      expect(await page.locator(".public-status").evaluate(node => node.scrollWidth <= node.clientWidth)).toBe(true);
      if (!custom) await page.screenshot({ path: testInfo.outputPath("status-" + width + ".png") });
    }
  }
});

test("Utilgængelig statusside kan hentes igen og viser en tom side uden fiktiv historik", async ({ page }, testInfo) => {
  let available = false;
  await page.setViewportSize({ width: 360, height: 420 });
  await page.route("**/api/public/boards/**", route => available
    ? route.fulfill({ json: { ...board, items: [], status: "empty" } })
    : route.fulfill({ status: 404, json: {} }));
  await page.goto("/b/TEST");
  await expect(page.getByRole("alert")).toContainText("Statussiden er ikke tilgængelig");
  await expect(page.locator(".pub-daddy")).toBeInViewport();
  await page.screenshot({ path: testInfo.outputPath("utilgaengelig.png") });
  available = true;
  await page.getByRole("button", { name: "Hent igen" }).click();
  await expect(page.getByText("Ingen overvågning")).toBeVisible();
  await expect(page.locator("header .pub-daddy")).toBeInViewport();
  await expect(page.getByRole("combobox", { name: "Historik" })).toHaveCount(0);
  await page.screenshot({ path: testInfo.outputPath("tom.png") });
});
