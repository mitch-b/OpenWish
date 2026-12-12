import { chromium, devices, firefox } from "playwright";
import crypto from "node:crypto";
import fs from "node:fs/promises";
import http from "node:http";
import path from "node:path";
import { verifyResponsiveSweep } from "./responsive-sweep.mjs";

const baseUrl = process.env.OPENWISH_BASE_URL ?? "http://web:8080";
const evidenceDirectory = process.env.OPENWISH_EVIDENCE_DIR ?? "/evidence";
const walkthroughDirectory = process.env.OPENWISH_WALKTHROUGH_DIR ?? evidenceDirectory;
const releaseVersion = process.env.OPENWISH_RELEASE_VERSION;
const ownerEmail = "playwright-owner@openwish.local";
const guestEmail = "playwright-guest@openwish.local";
const friendEmail = "playwright-friend@openwish.local";
const expectedManifest = {
  wishlistPublicId: "demo-family-gift-ideas",
  privateWishlistPublicId: "demo-private-ideas",
  friendWishlistPublicId: "demo-jordan-favorites",
  eventPublicId: "demo-holiday-gift-exchange"
};

async function runJourney(name, action) {
  const started = Date.now();
  console.log(`Starting browser journey: ${name}`);
  try {
    return await action();
  } finally {
    console.log(`Finished browser journey: ${name} (${((Date.now() - started) / 1000).toFixed(1)}s)`);
  }
}

async function waitUntilReady(request) {
  let lastError;

  for (let attempt = 1; attempt <= 60; attempt += 1) {
    try {
      const response = await request.get(`${baseUrl}/alive`);
      if (response.ok()) {
        return;
      }
      lastError = new Error(`Health check returned ${response.status()}.`);
    } catch (error) {
      lastError = error;
    }

    await new Promise(resolve => setTimeout(resolve, 2000));
  }

  throw lastError ?? new Error("OpenWish did not become ready.");
}

async function login(context, persona, expectedEmail) {
  const response = await context.request.post(`${baseUrl}/auth/dev-login?persona=${persona}`);
  if (!response.ok()) {
    throw new Error(`${persona} development login failed with ${response.status()}.`);
  }

  const userResponse = await context.request.get(`${baseUrl}/api/account/user`);
  if (!userResponse.ok()) {
    throw new Error(`${persona} account check failed with ${userResponse.status()}.`);
  }

  const user = await userResponse.json();
  if (user.email !== expectedEmail) {
    throw new Error(`Unexpected ${persona} user: ${JSON.stringify(user)}`);
  }

  return response.status();
}

function monitorPage(page) {
  const browserErrors = [];
  const failedResponses = [];

  page.on("console", message => {
    if (message.type() === "error") {
      browserErrors.push(message.text());
    }
  });
  page.on("pageerror", error => browserErrors.push(error.message));
  page.on("response", response => {
    if (response.status() >= 400) {
      failedResponses.push(`${response.status()} ${response.url()}`);
    }
  });

  return { browserErrors, failedResponses };
}

async function assertVisible(page, text) {
  await page.getByText(text, { exact: false }).filter({ visible: true }).first().waitFor({ state: "visible" });
}

// The add-item split button runs its remembered action; the other one is in its menu.
async function chooseAddAction(scope, actionName) {
  const primary = scope.locator('[data-testid="add-item-primary"]:not([disabled])');
  await primary.waitFor({ state: "visible" });
  if ((await primary.innerText()).trim() === actionName) {
    await primary.click();
    return;
  }

  await scope.getByRole("button", { name: "More add options" }).click();
  const alternate = scope.getByTestId("add-item-alternate");
  if ((await alternate.innerText()).trim() !== actionName) {
    throw new Error(`The add-item menu did not offer ${actionName}.`);
  }
  await alternate.click();
}

async function generateTotp(secret) {
  if (Date.now() % 30000 > 27000) {
    await new Promise(resolve => setTimeout(resolve, 3000));
  }

  const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
  let bits = "";
  for (const character of secret.replace(/\s/g, "").toUpperCase()) {
    const value = alphabet.indexOf(character);
    if (value < 0) {
      throw new Error("Authenticator key was not valid base32.");
    }
    bits += value.toString(2).padStart(5, "0");
  }

  const key = Buffer.from(
    Array.from({ length: Math.floor(bits.length / 8) }, (_, index) =>
      Number.parseInt(bits.slice(index * 8, (index + 1) * 8), 2))
  );
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30000)));
  const digest = crypto.createHmac("sha1", key).update(counter).digest();
  const offset = digest[digest.length - 1] & 0x0f;
  const value = (
    ((digest[offset] & 0x7f) << 24) |
    ((digest[offset + 1] & 0xff) << 16) |
    ((digest[offset + 2] & 0xff) << 8) |
    (digest[offset + 3] & 0xff)
  ) % 1000000;
  return value.toString().padStart(6, "0");
}

async function enableTwoFactorAuthentication(page, authenticatorKey) {
  const recoveryCodesHeading = page.getByRole("heading", { name: "Save your recovery codes" });
  const invalidCodeMessage = page.getByText("Verification code is invalid.", { exact: true });

  for (let attempt = 0; attempt < 2; attempt++) {
    const verificationCode = await generateTotp(authenticatorKey);
    await page.getByLabel("Verification code").fill(verificationCode);
    await page.getByLabel("Verification code").press("Enter");

    const verificationResult = await Promise.race([
      recoveryCodesHeading.waitFor({ state: "visible" }).then(() => "enabled"),
      invalidCodeMessage.waitFor({ state: "visible" }).then(() => "invalid")
    ]);

    if (verificationResult === "enabled") {
      return;
    }

    if (attempt === 1) {
      throw new Error("Authenticator setup rejected a fresh verification code.");
    }

    // Generate a fresh TOTP when the server rejected the previous code after its 30-second window.
  }
}

async function visit(page, route, expectedText, visitedRoutes) {
  let response;
  let lastError;

  for (let attempt = 0; attempt < 2; attempt++) {
    response = await page.goto(`${baseUrl}${route}`, { waitUntil: "domcontentloaded" });
    if (!response?.ok()) {
      throw new Error(`${route} returned ${response?.status() ?? "no response"}.`);
    }

    try {
      await assertVisible(page, expectedText);
      break;
    } catch (error) {
      lastError = error;
      if (attempt === 1) {
        throw lastError;
      }
    }
  }

  const blazorError = page.locator("#blazor-error-ui");
  if (await blazorError.isVisible()) {
    throw new Error(`Blazor error UI was visible on ${route}.`);
  }
  await assertNoEmptySpinnerStatuses(page, route);

  visitedRoutes.push(route);
  return response;
}

async function assertNoEmptySpinnerStatuses(page, route) {
  const emptyStatuses = await page.locator('.spinner-border[role="status"]').evaluateAll(elements =>
    elements
      .filter(element =>
        !element.getAttribute("aria-label")?.trim() &&
        !element.textContent?.trim())
      .map(element => element.outerHTML)
  );

  if (emptyStatuses.length > 0) {
    throw new Error(`${route} exposed empty spinner statuses: ${emptyStatuses.join(" | ")}`);
  }
}

async function screenshot(page, fileName, fullPage = false, preserveScroll = false, scrollSelector = null) {
  if (!preserveScroll) {
    await page.evaluate(() => window.scrollTo({ top: 0, left: 0, behavior: "instant" }));
  }
  await page.waitForTimeout(500);
  if (scrollSelector) {
    const target = page.locator(scrollSelector);
    await target.waitFor({ state: "visible" });
    await target.evaluate(element => {
      const top = window.scrollY + element.getBoundingClientRect().top - 96;
      window.scrollTo({ top: Math.max(0, top), left: 0, behavior: "instant" });
    });
  }
  await assertDesktopSidebarContinuity(page);
  await page.screenshot({
    path: path.join(walkthroughDirectory, fileName),
    fullPage
  });
}

async function assertDesktopSidebarContinuity(page) {
  const dimensions = await page.evaluate(() => {
    if (window.innerWidth <= 640) {
      return null;
    }

    const shell = document.querySelector(".page");
    const sidebar = document.querySelector(".sidebar");
    if (!shell || !sidebar) {
      throw new Error("The application shell is missing its desktop sidebar.");
    }

    return {
      shellHeight: shell.getBoundingClientRect().height,
      sidebarHeight: sidebar.getBoundingClientRect().height
    };
  });

  if (dimensions && dimensions.sidebarHeight + 1 < dimensions.shellHeight) {
    throw new Error(
      `Desktop sidebar ended at ${dimensions.sidebarHeight}px before the ${dimensions.shellHeight}px application shell.`
    );
  }
}

async function assertResponsiveWidths(page, viewports) {
  for (const viewport of viewports) {
    await page.setViewportSize(viewport);
    await page.waitForTimeout(100);

    const dimensions = await page.evaluate(() => ({
      viewportWidth: window.innerWidth,
      pageWidth: document.documentElement.scrollWidth
    }));
    if (dimensions.pageWidth > dimensions.viewportWidth) {
      throw new Error(
        `Page overflowed horizontally at ${viewport.width}x${viewport.height}: ` +
        `${dimensions.pageWidth}px content in a ${dimensions.viewportWidth}px viewport.`
      );
    }
  }
}

async function assertReturningDashboardWelcome(page) {
  const welcome = page.locator(".dashboard-welcome:not(.dashboard-welcome-loading)");
  await welcome.locator("h1").waitFor({ state: "visible" });
  if (await page.locator(".dashboard-hero-copy").count() !== 0 ||
      await page.getByText("Welcome to OpenWish").count() !== 0) {
    throw new Error("A returning user still saw the first-run dashboard welcome.");
  }
  if (await page.locator("h1").count() !== 1) {
    throw new Error("The dashboard did not expose exactly one page heading.");
  }
}

async function assertDashboardWelcomeWrapsLongNames(page, welcomeSelector, textSelectors, description) {
  // Measures a detached copy so Blazor's live DOM is never edited.
  const overflow = await page.evaluate(({ welcomeSelector, textSelectors }) => {
    const original = document.querySelector(welcomeSelector);
    if (!original) {
      return [`${welcomeSelector} was not found`];
    }
    const sandbox = document.createElement("div");
    sandbox.style.cssText = `position:absolute;left:0;top:0;width:${original.getBoundingClientRect().width}px;`;
    const copy = original.cloneNode(true);
    sandbox.append(copy);
    document.body.append(sandbox);
    try {
      const longName = "GrandmaRosalindsExtraordinarilyLongHolidayCookieAndGiftExchange2026";
      const problems = [];
      const bounds = copy.getBoundingClientRect();
      for (const selector of textSelectors) {
        const element = copy.querySelector(selector);
        if (!element) {
          problems.push(`${selector} was not found`);
          continue;
        }
        element.textContent = `${longName} ${element.textContent}`;
        const box = element.getBoundingClientRect();
        if (element.scrollWidth > element.clientWidth + 1 || box.right > bounds.right + 1) {
          problems.push(
            `${selector} overflowed (${element.scrollWidth}px of text in ${element.clientWidth}px, ` +
            `right edge ${Math.round(box.right)}px past ${Math.round(bounds.right)}px)`
          );
        }
      }
      return problems;
    } finally {
      sandbox.remove();
    }
  }, { welcomeSelector, textSelectors });

  if (overflow.length > 0) {
    throw new Error(`${description} did not wrap a long unspaced name: ${overflow.join("; ")}.`);
  }
}

async function recordDashboardWelcomeStates(page) {
  await page.addInitScript(() => {
    const states = [];
    window.__openWishWelcomeStates = states;
    const dashboardStates = [];
    window.__openWishDashboardStates = dashboardStates;
    const record = () => {
      const hero = document.querySelector(".dashboard-hero");
      const state = !hero
        ? "none"
        : hero.classList.contains("dashboard-welcome-loading")
          ? "loading"
          : hero.getAttribute("data-welcome") ?? "unknown";
      if (states[states.length - 1] !== state) {
        states.push(state);
      }

      const dashboard = document.querySelector(".dashboard-content");
      const dashboardState = !dashboard
        ? "missing"
        : dashboard.getAttribute("aria-busy") === "true"
          ? "loading"
          : [
              dashboard.querySelector(".quick-add-panel") ? "quick-add" : null,
              dashboard.querySelector(".attention-panel") ? "attention" : null,
              dashboard.querySelector(".collection-section:nth-child(1)") ? "recent" : null,
              dashboard.querySelector(".collection-section:nth-child(2)") ? "events" : null
            ].filter(Boolean).join(",");
      if (dashboardStates[dashboardStates.length - 1] !== dashboardState) {
        dashboardStates.push(dashboardState);
      }
    };
    new MutationObserver(record).observe(document, {
      subtree: true,
      childList: true,
      attributes: true,
      attributeFilter: ["class", "data-welcome", "aria-busy"]
    });
    record();
  });

  // Interactive pages may activate through a server circuit or WebAssembly, so track both kinds of traffic.
  const activity = { lastAt: Date.now() };
  const touch = () => { activity.lastAt = Date.now(); };
  page.on("request", touch);
  page.on("requestfinished", touch);
  page.on("websocket", socket => socket.on("framereceived", touch));
  return activity;
}

async function assertDashboardWelcomeSurvivesHydration(page, activity) {
  // The notification bell stays disabled until its renderer is interactive.
  await page.locator(".notification-bell:not([disabled])").waitFor({ state: "visible", timeout: 60000 })
    .catch(error => {
      throw new Error(`The dashboard never became interactive: ${error.message}`);
    });
  const deadline = Date.now() + 15000;
  while (Date.now() - activity.lastAt < 1500 && Date.now() < deadline) {
    await page.waitForTimeout(100);
  }

  const states = await page.evaluate(() => window.__openWishWelcomeStates ?? []);
  const firstSettled = states.findIndex(state => state !== "none" && state !== "loading");
  if (firstSettled < 0 || states.slice(firstSettled).includes("loading")) {
    throw new Error(
      `The dashboard welcome fell back to its loading placeholder after it rendered: ${states.join(" -> ")}.`
    );
  }
}

async function assertDashboardContentSurvivesHydration(page) {
  const states = await page.evaluate(() => window.__openWishDashboardStates ?? []);
  const firstLoaded = states.findIndex(state =>
    state.includes("quick-add") &&
    state.includes("attention") &&
    state.includes("recent") &&
    state.includes("events"));

  if (firstLoaded < 0 || states.slice(firstLoaded).includes("loading")) {
    throw new Error(
      `The dashboard content fell back to loading after it rendered: ${states.join(" -> ")}.`
    );
  }
}

async function assertMinimumTouchTarget(locator, description) {
  let bounds = await locator.boundingBox();
  if (!bounds) {
    // WebAssembly hydration replaces prerendered nodes, which can detach the element between lookup and measurement.
    await locator.waitFor({ state: "visible", timeout: 5000 }).catch(() => {});
    bounds = await locator.boundingBox();
  }
  const subpixelTolerance = 0.01;
  if (!bounds ||
      bounds.width + subpixelTolerance < 44 ||
      bounds.height + subpixelTolerance < 44) {
    throw new Error(
      `${description} measured ${bounds?.width ?? 0}x${bounds?.height ?? 0}px; expected at least 44x44px.`
    );
  }
}

async function verifyCompactFilters(page) {
  const panel = page.locator("#wishlist-filters");
  const toggle = page.getByRole("button", { name: /^Filters(?:\s+\d+)?$/ });
  const measurements = [];
  for (const [name, viewport, maximumHeight] of [
    ["desktop", { width: 1440, height: 1000 }, 420],
    ["tablet", { width: 900, height: 1000 }, 460],
    ["mobile", { width: 390, height: 844 }, 650]
  ]) {
    await page.setViewportSize(viewport);
    await panel.scrollIntoViewIfNeeded();
    await page.waitForTimeout(500);
    const height = await panel.evaluate(element => element.getBoundingClientRect().height);
    if (height > maximumHeight) {
      throw new Error(`${name} wishlist filters use ${height}px; expected at most ${maximumHeight}px.`);
    }
    for (const control of await panel.locator("button, input[type=range]").all()) {
      await assertMinimumTouchTarget(control, `${name} filter control`);
    }
    await assertNoHorizontalScroll(page, `${name} expanded filters`);
    await page.screenshot({ path: path.join(walkthroughDirectory, `compact-filters-${name}.png`) });
    measurements.push({ name, height });
  }
  await page.setViewportSize({ width: 390, height: 844 });
  await page.evaluate(() => document.documentElement.setAttribute("data-theme", "dark"));
  await page.waitForTimeout(500);
  await page.screenshot({ path: path.join(walkthroughDirectory, "compact-filters-dark-mobile.png") });
  await page.evaluate(() => document.documentElement.setAttribute("data-theme", "light"));
  await page.setViewportSize({ width: 1440, height: 1000 });
  await panel.getByRole("button", { name: "High", exact: true }).click();
  await panel.getByRole("button", { name: "High", pressed: true }).waitFor();
  await toggle.focus();
  await page.keyboard.press("Enter");
  await panel.waitFor({ state: "detached" });
  await page.getByRole("button", { name: "Remove priority filter" }).waitFor({ state: "visible" });
  await page.keyboard.press("Enter");
  await panel.getByRole("button", { name: "High", pressed: true }).waitFor({ state: "visible" });
  await panel.getByRole("button", { name: "Clear all filters" }).click();
  await assertResponsiveWidths(page, [{ width: 320, height: 568 }]);
  await page.setViewportSize({ width: 1440, height: 1000 });
  await fs.writeFile(
    path.join(evidenceDirectory, "compact-filter-measurements.json"),
    JSON.stringify(measurements, null, 2)
  );
}

async function verifyCompactItemDialog(page, dialog) {
  for (const [name, viewport] of [
    ["desktop", { width: 1440, height: 1000 }],
    ["tablet", { width: 900, height: 1000 }],
    ["mobile", { width: 390, height: 844 }]
  ]) {
    await page.setViewportSize(viewport);
    await page.waitForTimeout(500);
    const layout = await dialog.evaluate(element => {
      const header = element.querySelector(".modal-header");
      const body = element.querySelector(".modal-body");
      const footer = element.querySelector(".modal-footer");
      const currency = element.querySelector("#price-currency").getBoundingClientRect();
      const amount = element.querySelector("#price").getBoundingClientRect();
      return {
        priceAligned: Math.abs(currency.top - amount.top) < 1 && amount.width >= 100,
        headerHeight: header.getBoundingClientRect().height,
        bodyPadding: Number.parseFloat(getComputedStyle(body).paddingTop),
        footerTop: footer.getBoundingClientRect().top,
        footerBottom: footer.getBoundingClientRect().bottom
      };
    });
    if (!layout.priceAligned || layout.headerHeight > 80 || layout.bodyPadding > 16 ||
        layout.footerTop < 0 || layout.footerBottom > viewport.height) {
      throw new Error(`${name} item dialog lost compact insets or reachable actions: ${JSON.stringify(layout)}`);
    }
    for (const action of await dialog.locator(".modal-footer button:not([hidden]), .btn-close").all()) {
      await assertMinimumTouchTarget(action, `${name} item dialog action`);
    }
    await assertNoHorizontalScroll(page, `${name} item dialog`);
    await page.screenshot({ path: path.join(walkthroughDirectory, `compact-item-dialog-${name}.png`) });
  }
  await page.evaluate(() => document.documentElement.setAttribute("data-theme", "dark"));
  await dialog.getByRole("button", { name: "More add options" }).click();
  await dialog.getByTestId("add-item-alternate").waitFor({ state: "visible" });
  await assertNoHorizontalScroll(page, "mobile item dialog add menu");
  await dialog.locator("[data-split-action]").evaluate(element =>
    Promise.all(element.getAnimations({ subtree: true }).map(animation => animation.finished)));
  await page.screenshot({ path: path.join(walkthroughDirectory, "compact-item-dialog-add-menu-dark-mobile.png") });
  await page.keyboard.press("Escape");
  await dialog.getByTestId("add-item-alternate").waitFor({ state: "detached" });
  await page.evaluate(() => document.documentElement.setAttribute("data-theme", "light"));
  await page.setViewportSize({ width: 1440, height: 1000 });
}

async function verifyCompactItemForm(page) {
  for (const [name, viewport] of [
    ["desktop", { width: 1440, height: 1000 }],
    ["tablet", { width: 900, height: 1000 }],
    ["mobile", { width: 390, height: 844 }]
  ]) {
    await page.setViewportSize(viewport);
    const columns = await page.locator(".item-fields").evaluate(element =>
      getComputedStyle(element).gridTemplateColumns.split(" ").length);
    if (columns !== (name === "mobile" ? 1 : 2)) {
      throw new Error(`${name} idea form has ${columns} columns instead of the compact responsive layout.`);
    }
    await assertNoHorizontalScroll(page, `${name} idea form`);
    await screenshot(page, `compact-item-form-${name}.png`);
  }
  await page.setViewportSize({ width: 1440, height: 1000 });
}

async function verifyCompactEventForm(page) {
  const celebration = page.locator(".event-type-options").getByRole("button", { name: /^Birthday/ });
  const exchange = page.locator(".event-type-options").getByRole("button", { name: /^Gift exchange/ });
  await page.locator("#name").fill("Compact layout verification");
  await celebration.focus();
  await page.keyboard.press("Enter");
  await page.locator(".exchange-style-options").waitFor({ state: "detached" });
  await exchange.focus();
  await page.keyboard.press("Enter");
  await page.locator(".exchange-style-options").waitFor({ state: "visible" });
  if (await page.locator("#name").inputValue() !== "Compact layout verification") {
    throw new Error("Changing event types discarded the event name.");
  }
  await page.locator("#name").fill("");
  const measurements = [];
  for (const [name, viewport, maximumHeight] of [
    ["desktop", { width: 1440, height: 1000 }, 850],
    ["tablet", { width: 900, height: 1000 }, 1070],
    ["mobile", { width: 390, height: 844 }, 1200]
  ]) {
    await page.setViewportSize(viewport);
    const height = await page.locator("main form").evaluate(element => element.getBoundingClientRect().height);
    const columns = await page.locator(".event-type-options").evaluate(element =>
      getComputedStyle(element).gridTemplateColumns.split(" ").length);
    if (columns !== (name === "mobile" ? 1 : 2)) {
      throw new Error(`${name} event choices use ${columns} columns instead of fitting the available form width.`);
    }
    if (height > maximumHeight) {
      throw new Error(`${name} event form uses ${height}px; expected at most ${maximumHeight}px.`);
    }
    for (const choice of await page.locator(".event-type-option, .exchange-style-option").all()) {
      await assertMinimumTouchTarget(choice, `${name} event choice`);
    }
    await assertNoHorizontalScroll(page, `${name} event form`);
    await screenshot(page, `compact-event-form-${name}.png`);
    measurements.push({ name, height });
  }
  await page.evaluate(() => document.documentElement.setAttribute("data-theme", "dark"));
  await screenshot(page, "compact-event-form-dark-mobile.png");
  await page.evaluate(() => document.documentElement.setAttribute("data-theme", "light"));
  await page.setViewportSize({ width: 1440, height: 1000 });
  await fs.writeFile(
    path.join(evidenceDirectory, "compact-event-measurements.json"),
    JSON.stringify(measurements, null, 2)
  );
}

async function assertTextContrast(locator, description) {
  const calculateContrast = element => {
    const parseColor = value => {
      const channels = value.match(/[\d.]+/g)?.map(Number) ?? [];
      return {
        red: channels[0] ?? 0,
        green: channels[1] ?? 0,
        blue: channels[2] ?? 0,
        alpha: channels[3] ?? 1
      };
    };
    const luminance = color => {
      const channels = [color.red, color.green, color.blue].map(channel => {
        const normalized = channel / 255;
        return normalized <= 0.04045
          ? normalized / 12.92
          : Math.pow((normalized + 0.055) / 1.055, 2.4);
      });
      return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2];
    };

    const foreground = parseColor(getComputedStyle(element).color);
    let backgroundElement = element;
    let background = parseColor(getComputedStyle(backgroundElement).backgroundColor);
    while (background.alpha === 0 && backgroundElement.parentElement) {
      backgroundElement = backgroundElement.parentElement;
      background = parseColor(getComputedStyle(backgroundElement).backgroundColor);
    }

    const foregroundLuminance = luminance(foreground);
    const backgroundLuminance = luminance(background);
    return (Math.max(foregroundLuminance, backgroundLuminance) + 0.05) /
      (Math.min(foregroundLuminance, backgroundLuminance) + 0.05);
  };

  let contrast = await locator.evaluate(calculateContrast);
  for (let attempt = 0; contrast < 4.5 && attempt < 10; attempt += 1) {
    await new Promise(resolve => setTimeout(resolve, 100));
    contrast = await locator.evaluate(calculateContrast);
  }

  if (contrast < 4.5) {
    throw new Error(`${description} contrast was ${contrast.toFixed(2)}:1; expected at least 4.5:1.`);
  }
}

async function assertNavigationTheme(page, theme) {
  const navigation = page.locator("#primary-navigation");
  const link = navigation.getByRole("link", { name: "Wishlists", exact: true });
  const footerLink = navigation.getByRole("link", { name: "What's new", exact: true });
  await link.waitFor({ state: "visible" });
  await Promise.all([link, footerLink].map(target => target.evaluate(async element => {
    getComputedStyle(element).color;
    await Promise.all(element.getAnimations().map(animation => animation.finished));
  })));
  const { foreground, backgrounds, footerColor, versionColor, versionOpacity } = await navigation.evaluate(panel => {
    const surface = matchMedia("(min-width: 641px)").matches ? panel.closest(".sidebar") : panel;
    const parse = color => color.match(/[\d.]+/g).slice(0, 3).map(Number);
    const gradientColors = getComputedStyle(surface).backgroundImage.match(/rgba?\([^)]+\)/g) ?? [];
    const versionStyle = getComputedStyle(panel.querySelector(".nav-footer .settings-summary"));
    const versionChannels = versionStyle.color.match(/[\d.]+/g).map(Number);
    return {
      foreground: parse(getComputedStyle(panel.querySelector('a[href="wishlists"]')).color),
      backgrounds: gradientColors.slice(-2).map(parse),
      footerColor: parse(getComputedStyle(panel.querySelector('a[href="whats-new"]')).color),
      versionColor: versionChannels.slice(0, 3),
      versionOpacity: (versionChannels[3] ?? 1) * Number(versionStyle.opacity)
    };
  });
  const luminance = color => {
    const channels = color.map(value => {
      const channel = value / 255;
      return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4;
    });
    return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2];
  };
  if (backgrounds.length !== 2 ||
      backgrounds.some(color => theme === "light" ? luminance(color) < 0.7 : luminance(color) > 0.1)) {
    throw new Error(`${theme} navigation did not use a matching surface.`);
  }
  for (const background of backgrounds) {
    const versionComposite = versionColor.map((channel, index) =>
      channel * versionOpacity + background[index] * (1 - versionOpacity));
    for (const [description, color] of [["navigation", foreground], ["navigation account menu", versionComposite]]) {
      const levels = [luminance(color), luminance(background)];
      const contrast = (Math.max(...levels) + 0.05) / (Math.min(...levels) + 0.05);
      if (contrast < 4.5) {
        throw new Error(`${theme} ${description} contrast was ${contrast.toFixed(2)}:1.`);
      }
    }
  }
  if (foreground.join() !== footerColor.join()) {
    throw new Error(`${theme} navigation footer did not use the same text color as its links.`);
  }
  await assertMinimumTouchTarget(footerLink, `${theme} navigation footer link`);
}

async function verifyWishlistCardNavigation(page, manifest, visitedRoutes, screenshotPrefix) {
  const route = `/wishlists/${manifest.wishlistPublicId}`;
  const link = page.locator(".wishlist-card-link", { hasText: "Family Gift Ideas" });
  const card = page.locator(".wishlist-card").filter({ has: link });
  const returnToCards = async () => {
    await visit(page, "/wishlists", "Family Gift Ideas", visitedRoutes);
    await page.waitForLoadState("networkidle");
    const search = page.getByRole("searchbox", { name: "Search wishlists" });
    await search.fill("Family");
    await page.getByRole("status").filter({ hasText: "1 wishlist found." }).waitFor({ state: "attached" });
    const clearSearch = page.getByRole("button", { name: "Clear wishlist search" });
    await clearSearch.click();
    await clearSearch.waitFor({ state: "hidden" });
  };
  await page.waitForLoadState("networkidle");
  await link.waitFor({ state: "visible" });
  await page.keyboard.press("Tab");
  await link.focus();
  const focusStyle = await card.evaluate(element => getComputedStyle(element).outlineStyle);
  if (focusStyle !== "solid") {
    throw new Error("Keyboard focus did not outline the whole wishlist card.");
  }
  await card.scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(walkthroughDirectory, `${screenshotPrefix}.png`) });
  await page.keyboard.press("Enter");
  await page.waitForURL(`${baseUrl}${route}`);
  await returnToCards();

  for (const selector of [".wishlist-card-icon", ".wishlist-meta"]) {
    const target = card.locator(selector);
    await target.scrollIntoViewIfNeeded();
    const bounds = await target.boundingBox();
    if (!bounds) {
      throw new Error(`Wishlist card region ${selector} was not visible.`);
    }
    await page.mouse.click(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
    await page.waitForURL(`${baseUrl}${route}`);
    await returnToCards();
  }
  await card.scrollIntoViewIfNeeded();
  const bounds = await card.boundingBox();
  await page.mouse.click(bounds.x + 10, bounds.y + 10);
  await page.waitForURL(`${baseUrl}${route}`);
  await returnToCards();

  const overflow = card.getByRole("button", { name: "Actions for Family Gift Ideas" });
  await verifyOverflowHover(page, overflow);
  await page.screenshot({ path: path.join(walkthroughDirectory, `${screenshotPrefix}-hover.png`) });
  await overflow.click();
  const deleteAction = card.getByRole("button", { name: "Delete", exact: true });
  await deleteAction.waitFor({ state: "visible" });
  if (new URL(page.url()).pathname !== "/wishlists") {
    throw new Error("The wishlist overflow menu navigated instead of opening.");
  }
  await deleteAction.scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(walkthroughDirectory, `${screenshotPrefix}-overflow.png`) });
  await deleteAction.click();
  const dialog = page.getByRole("dialog", { name: "Delete wishlist", exact: true });
  await dialog.waitFor({ state: "visible" });
  await screenshot(page, `${screenshotPrefix}-delete-confirmation.png`);
  if (new URL(page.url()).pathname !== "/wishlists") {
    throw new Error("A wishlist overflow action navigated instead of opening its confirmation.");
  }
  await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
  await dialog.waitFor({ state: "hidden" });
  if (!(await overflow.evaluate(element => element === document.activeElement))) {
    throw new Error("Canceling wishlist deletion did not return focus to its overflow button.");
  }
  await page.keyboard.press("Enter");
  await deleteAction.waitFor({ state: "visible" });
  await page.keyboard.press("Escape");
  await deleteAction.waitFor({ state: "hidden" });
}

async function verifyOverflowHover(page, overflow) {
  await page.mouse.move(0, 0);
  await page.waitForTimeout(250);
  const restingBackground = await overflow.evaluate(element => getComputedStyle(element).backgroundColor);
  await overflow.hover();
  await page.waitForTimeout(250);
  const hoveredBackground = await overflow.evaluate(element => getComputedStyle(element).backgroundColor);
  if (restingBackground === hoveredBackground || hoveredBackground === "rgba(0, 0, 0, 0)") {
    throw new Error("The card overflow button did not show a visible hover background.");
  }
}

async function verifyEventCardNavigation(page, eventPublicId, visitedRoutes) {
  const route = `/events/${eventPublicId}`;
  const card = page.locator(".event-card").filter({ hasText: "Neighborhood Gift Exchange" });
  const link = card.locator(".event-card-link");
  const waitForEventsLoaded = () =>
    page.locator('section[aria-labelledby="events-list-title"][aria-busy="false"]')
      .waitFor({ state: "visible" });
  const returnToCards = async () => {
    await visit(page, "/events", "Neighborhood Gift Exchange", visitedRoutes);
    await page.waitForLoadState("networkidle");
    await waitForEventsLoaded();
  };
  await waitForEventsLoaded();
  for (const viewport of [
    { width: 1440, height: 1000, name: "desktop" },
    { width: 390, height: 700, name: "mobile" }
  ]) {
    await page.setViewportSize({ width: viewport.width, height: viewport.height });
    await page.keyboard.press("Tab");
    await link.focus();
    if (await card.evaluate(element => getComputedStyle(element).outlineStyle) !== "solid") {
      throw new Error("Keyboard focus did not outline the whole event card.");
    }
    await page.keyboard.press("Enter");
    await page.waitForURL(`${baseUrl}${route}`);
    await returnToCards();
    for (const selector of [".card-owner", ".event-card-icon", ".event-meta", ".event-status"]) {
      const target = card.locator(selector);
      await target.scrollIntoViewIfNeeded();
      const bounds = await target.boundingBox();
      if (!bounds) throw new Error(`Event card region ${selector} was not visible.`);
      await page.mouse.click(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
      await page.waitForURL(`${baseUrl}${route}`);
      await returnToCards();
    }
    await card.scrollIntoViewIfNeeded();
    const bounds = await card.boundingBox();
    await page.mouse.click(bounds.x + 10, bounds.y + 10);
    await page.waitForURL(`${baseUrl}${route}`);
    await returnToCards();
    const overflow = card.getByRole("button", { name: "Actions for Neighborhood Gift Exchange" });
    await assertMinimumTouchTarget(overflow, "Event overflow action");
    await verifyOverflowHover(page, overflow);
    await page.screenshot({ path: path.join(walkthroughDirectory, `event-cards-${viewport.name}-hover.png`) });
    await overflow.click();
    const deleteAction = card.getByRole("button", { name: "Delete", exact: true });
    await deleteAction.waitFor({ state: "visible" });
    await deleteAction.click();
    const dialog = page.getByRole("dialog", { name: "Delete event", exact: true });
    await dialog.waitFor({ state: "visible" });
    if (new URL(page.url()).pathname !== "/events") {
      throw new Error("An event overflow action navigated instead of opening its confirmation.");
    }
    await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
    await dialog.waitFor({ state: "detached" });
    if (!(await overflow.evaluate(element => element === document.activeElement))) {
      throw new Error("Canceling event deletion did not restore focus to the overflow button.");
    }
  }
  await page.setViewportSize({ width: 1440, height: 1000 });
}

async function restoreWishlistSharing(page, manifest, friendName) {
  const managementPath = `/wishlists/${manifest.wishlistPublicId}/manage`;
  if (new URL(page.url()).pathname !== managementPath) {
    await page.goto(`${baseUrl}${managementPath}`, { waitUntil: "domcontentloaded" });
  }
  await assertVisible(page, "Manage wishlist");
  await page.getByRole("navigation", { name: "Wishlist settings sections" }).getByRole("link", { name: "Sharing" }).click();
  await page.waitForTimeout(2000);

  try {
    if (friendName) {
      const removeAccess = page.getByRole("button", { name: `Remove access for ${friendName}` });
      if (await removeAccess.isVisible()) {
        await removeAccess.click();
        await page.getByRole("status").filter({ hasText: "Access removed for" }).waitFor({ state: "visible" });
      }
    }
  } finally {
    await page.getByRole("navigation", { name: "Wishlist settings sections" }).getByRole("link", { name: "Wishlist details" }).click();
    const allFriendsVisibility = page.getByRole("radio", { name: /^Share with all friends/ });
    await allFriendsVisibility.check({ force: true });
    await page.getByRole("button", { name: "Save changes" }).click();
    await page.getByRole("navigation", { name: "Wishlist settings sections" }).getByRole("link", { name: "Sharing" }).click();
    await page.locator(".status-all").waitFor({ state: "visible" });
  }
}

async function verifySpecificFriendManagement(page, manifest, screenshotName) {
  const settings = page.getByRole("navigation", { name: "Wishlist settings sections" });
  await settings.getByRole("link", { name: "Wishlist details" }).click();
  let sharedFriendName;
  try {
    await page.waitForTimeout(2000);
    const specificFriendsVisibility = page.getByRole("radio", { name: /^Share with specific friends/ });
    await specificFriendsVisibility.check({ force: true });
    await page.getByRole("button", { name: "Save changes" }).click();
    await settings.getByRole("link", { name: "Sharing" }).click();

    const friendAccessSelect = page.getByLabel("Friend to share with");
    await friendAccessSelect.waitFor({ state: "visible" });
    await friendAccessSelect.selectOption({ index: 1 });
    sharedFriendName = await friendAccessSelect.locator("option:checked").textContent();
    await page.getByRole("button", { name: "Share", exact: true }).click();
    await page.getByRole("status").filter({ hasText: "Access granted to" }).waitFor({ state: "visible" });

    const specificFriendsBadge = page.locator(".status-specific");
    await specificFriendsBadge.waitFor({ state: "visible" });
    await assertTextContrast(specificFriendsBadge, "Specific friends status");
    await assertTextContrast(page.locator(".friend-avatar").first(), "Friend avatar initial");
    await screenshot(page, screenshotName);
  } finally {
    await restoreWishlistSharing(page, manifest, sharedFriendName?.trim());
  }
}

async function verifyExternalLogin(browser, results) {
  for (const isMobile of [false, true]) {
    await verifyExternalLoginHandoff(browser, results, isMobile);
  }
}

async function verifyExternalLoginHandoff(browser, results, isMobile) {
  const context = await browser.newContext({
    viewport: isMobile ? { width: 390, height: 844 } : { width: 1440, height: 1000 },
    colorScheme: isMobile ? "dark" : "light",
    isMobile
  });
  const page = await context.newPage();
  const diagnostics = monitorPage(page);
  const visitedRoutes = [];
  let handoffTimer;

  try {
    // Playwright routes do not intercept subsequent requests in a redirect chain.
    // Intercept at the protocol level so the real 302 runs without contacting Google.
    const session = await context.newCDPSession(page);
    await session.send("Fetch.enable", {
      patterns: [{ urlPattern: "https://accounts.google.com/*", requestStage: "Request" }]
    });
    const authorizationRequest = new Promise((resolve, reject) => {
      session.on("Fetch.requestPaused", event => {
        const isAuthorization = event.resourceType === "Document" &&
          new URL(event.request.url).pathname === "/o/oauth2/v2/auth";
        session.send("Fetch.fulfillRequest", {
          requestId: event.requestId,
          responseCode: isAuthorization ? 200 : 204,
          responseHeaders: [{ name: "Content-Type", value: "text/html" }],
          body: isAuthorization
            ? Buffer.from("<h1>Google authorization boundary</h1>").toString("base64")
            : ""
        }).then(() => {
          if (isAuthorization) {
            resolve(event.request);
          }
        }, reject);
      });
    });
    const returnUrl = isMobile ? "/wishlists" : "/";
    const query = `?ReturnUrl=${encodeURIComponent(returnUrl)}`;
    const signInButton = page.getByRole("button", { name: "Continue with Google" });
    for (const [route, emailAction] of [["Register", "Create account"], ["Login", "Sign in"]]) {
      await visit(page, `/Account/${route}${query}`, "Use an existing account", visitedRoutes);
      const password = page.getByLabel("Password", { exact: true });
      const emailButton = page.getByRole("button", { name: emailAction, exact: true });
      const providerBox = await signInButton.boundingBox();
      const passwordBox = await password.boundingBox();
      const emailButtonBox = await emailButton.boundingBox();
      if (!providerBox || !passwordBox || !emailButtonBox ||
          providerBox.y + providerBox.height > Math.min(passwordBox.y, page.viewportSize().height) ||
          providerBox.width < emailButtonBox.width ||
          await page.locator(".auth-card input[autofocus]").count() > 0) {
        throw new Error(`The provider action on ${route} must be visible before the password form and at least as wide.`);
      }
      await assertMinimumTouchTarget(signInButton, `${route} with Google`);
      await screenshot(page, `${route.toLowerCase()}-providers-${isMobile ? "mobile" : "desktop"}.png`);
    }

    const externalLoginForm = page.locator("form.external-login-form");
    if (await externalLoginForm.getAttribute("data-enhance") !== "false") {
      throw new Error("External login must use a full browser navigation for the OAuth handoff.");
    }
    if (await externalLoginForm.getAttribute("action") !== "/Account/PerformExternalLogin") {
      throw new Error("External login must post to the root-relative challenge endpoint.");
    }

    const challengeResponse = page.waitForResponse(response =>
      response.request().method() === "POST" &&
      new URL(response.url()).pathname === "/Account/PerformExternalLogin"
    );

    const handoffTimeout = new Promise((_, reject) => {
      handoffTimer = setTimeout(() => reject(new Error(
        `Google authorization handoff timed out at ${page.url()}. Browser diagnostics: ${[
          ...diagnostics.browserErrors, ...diagnostics.failedResponses
        ].join(" | ") || "none"}`
      )), 10000);
    });
    const [response, authorization] = await Promise.race([
      Promise.all([
        challengeResponse,
        authorizationRequest,
        page.getByRole("heading", { name: "Google authorization boundary", exact: true }).waitFor(),
        signInButton.click({ noWaitAfter: true })
      ]),
      handoffTimeout
    ]);
    const postData = response.request().postData();
    if (postData === null) {
      throw new Error("Google sign-in challenge POST had no form body.");
    }
    const formData = new URLSearchParams(postData);
    if (formData.get("provider") !== "Google" || formData.get("ReturnUrl") !== returnUrl) {
      throw new Error("Google sign-in did not preserve the provider and return destination.");
    }
    if (response.status() !== 302) {
      throw new Error(`Google sign-in challenge returned ${response.status()} instead of a redirect.`);
    }
    const authorizationUrl = new URL(authorization.url);
    if (authorizationUrl.origin !== "https://accounts.google.com" ||
        authorizationUrl.pathname !== "/o/oauth2/v2/auth" ||
        authorizationUrl.searchParams.get("redirect_uri") !== `${baseUrl}/signin-google` ||
        authorizationUrl.searchParams.get("response_type") !== "code" ||
        !authorizationUrl.searchParams.get("state") ||
        page.url() !== authorizationUrl.href ||
        response.headers()["location"] !== authorizationUrl.href) {
      throw new Error("Google sign-in did not navigate to the expected OAuth authorization URL.");
    }
    if (diagnostics.browserErrors.length > 0 || diagnostics.failedResponses.length > 0) {
      throw new Error(`External login browser failures: ${[
        ...diagnostics.browserErrors, ...diagnostics.failedResponses
      ].join(" | ")}`);
    }

    results.push({
      scenario: isMobile ? "mobile-external-login" : "desktop-external-login",
      visitedRoutes,
      assertions: ["Provider actions appear before email forms on sign-in and registration without input autofocus"],
      challengeStatus: response.status(),
      authorizationOrigin: authorizationUrl.origin,
      redirectUri: authorizationUrl.searchParams.get("redirect_uri")
    });
  } finally {
    clearTimeout(handoffTimer);
    await context.close();
  }
}

async function verifyOwnerJourney(browser, manifest, results) {
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
  const page = await context.newPage();
  const diagnostics = monitorPage(page);
  const visitedRoutes = [];
  const loginStatus = await login(context, "owner", ownerEmail);
  const homeResponse = await visit(page, "/", "Quick add an idea", visitedRoutes);
  const contentSecurityPolicy = homeResponse.headers()["content-security-policy"];
  if (!contentSecurityPolicy?.includes("frame-ancestors 'none'")) {
    throw new Error("The home page did not include the expected Content-Security-Policy.");
  }
  if (homeResponse.headers()["x-content-type-options"] !== "nosniff") {
    throw new Error("The home page did not include X-Content-Type-Options: nosniff.");
  }

  // B1: the installable app ships a worker that only caches the offline page.
  const workerResponse = await context.request.get(`${baseUrl}/service-worker.js`);
  const workerSource = await workerResponse.text();
  if (!workerResponse.ok() || !workerSource.includes("offline.html") || /\/api\//.test(workerSource)) {
    throw new Error("The service worker was missing or caches API responses.");
  }
  const offlineResponse = await context.request.get(`${baseUrl}/offline.html`);
  if (!offlineResponse.ok() || !(await offlineResponse.text()).includes("You're offline")) {
    throw new Error("The offline page was not served.");
  }
  // Browsers only register workers on secure origins; the compose stack uses plain http://web.
  const workerRegistered = await page.evaluate(async () => {
    if (!window.isSecureContext) return true;
    return Boolean(await navigator.serviceWorker?.getRegistration());
  });
  if (!workerRegistered) {
    throw new Error("The service worker was not registered on the home page.");
  }

  const notificationsResponse = await context.request.get(`${baseUrl}/api/notifications?includeRead=true`);
  if (!notificationsResponse.ok()) {
    throw new Error(`Owner notifications returned ${notificationsResponse.status()}.`);
  }
  const notifications = await notificationsResponse.json();
  const notificationPublicId = notifications[0]?.publicId;
  if (!notificationPublicId) {
    throw new Error("Owner security checks require a seeded notification.");
  }

  const itemsResponse = await context.request.get(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items`
  );
  const ownerItems = await itemsResponse.json();
  if (ownerItems.some(item => item.reservations?.length > 0)) {
    throw new Error("Wishlist owner received reservation details.");
  }

  const unsafeItem = { ...ownerItems[0], url: "javascript:alert(1)" };
  const unsafeItemResponse = await context.request.put(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items/${unsafeItem.id}`,
    { data: unsafeItem }
  );
  if (unsafeItemResponse.status() !== 400) {
    throw new Error(`Unsafe wishlist URL returned ${unsafeItemResponse.status()}, expected 400.`);
  }

  const privateScrape = await context.request.post(`${baseUrl}/api/products/scrape`, {
    data: { productUrl: "http://127.0.0.1:8080/" }
  });
  if (privateScrape.status() !== 204) {
    throw new Error(`Private-network scrape returned ${privateScrape.status()}, expected 204.`);
  }

  await assertVisible(page, "Family Gift Ideas");
  await assertVisible(page, "Holiday Gift Exchange");
  await assertVisible(page, "Friend requests");
  if (await page.locator(".dashboard-content").getAttribute("aria-busy") !== "false") {
    throw new Error("The loaded dashboard remained marked as busy.");
  }
  await assertReturningDashboardWelcome(page);
  const ownerWelcome = page.locator(".dashboard-welcome");
  await ownerWelcome
    .getByRole("heading", { level: 1, name: /^Holiday Gift Exchange is (today|tomorrow|in \d+ days)\.$/ })
    .waitFor({ state: "visible" });
  await ownerWelcome.getByText("Names have been drawn", { exact: false }).waitFor({ state: "visible" });
  if ((await ownerWelcome.textContent()).includes("JordanDemo")) {
    throw new Error("The dashboard welcome revealed the owner's gift exchange match.");
  }
  const openEventAction = ownerWelcome.getByRole("link", { name: "Open event" });
  if (await openEventAction.getAttribute("href") !== `/events/${manifest.eventPublicId}`) {
    throw new Error("The dashboard welcome did not link to the upcoming event.");
  }
  await assertMinimumTouchTarget(openEventAction, "Dashboard welcome action");
  await page.evaluate(() => window.theme.setPreference("light"));
  await assertNavigationTheme(page, "light");
  await screenshot(page, "home-dashboard.png");
  await screenshot(page, "readme-home.png", false);
  await page.evaluate(() => window.theme.setPreference("dark"));
  await assertNavigationTheme(page, "dark");
  await screenshot(page, "navigation-desktop-dark.png");
  await page.evaluate(() => window.theme.setPreference("system"));

  await visit(page, "/wishlists", "Keep your ideas handy and browse lists friends shared.", visitedRoutes);
  const ownedWishlistsResponse = await context.request.get(`${baseUrl}/api/wishlists`);
  const friendWishlistsResponse = await context.request.get(`${baseUrl}/api/wishlists/friends`);
  if (!ownedWishlistsResponse.ok() || !friendWishlistsResponse.ok()) {
    throw new Error(`Wishlist API returned ${ownedWishlistsResponse.status()} / ${friendWishlistsResponse.status()}.`);
  }
  const ownedWishlists = await ownedWishlistsResponse.json();
  const friendWishlists = await friendWishlistsResponse.json();
  if (!Array.isArray(ownedWishlists) ||
      !ownedWishlists.some(wishlist => wishlist.publicId === manifest.wishlistPublicId) ||
      !Array.isArray(friendWishlists) ||
      !friendWishlists.some(wishlist => wishlist.publicId === manifest.friendWishlistPublicId)) {
    throw new Error("Authenticated wishlist API did not return the expected owned and shared lists.");
  }
  await assertVisible(page, "Family Gift Ideas");
  await assertVisible(page, "Private Ideas");
  if (await page.locator("#my-wishlists-panel").getAttribute("aria-busy") !== "false") {
    throw new Error("The loaded personal wishlist panel remained marked as busy.");
  }
  await page.getByRole("heading", { name: "Your collection" }).waitFor({ state: "visible" });
  await assertVisible(page, "Ideas saved");
  await assertVisible(page, "Shared lists");
  const wishlistSearch = page.getByRole("searchbox", { name: "Search wishlists" });
  if (await wishlistSearch.getAttribute("aria-controls") !== "wishlist-results") {
    throw new Error("Wishlist discovery search does not identify its results.");
  }
  await wishlistSearch.fill("Private");
  await page.getByRole("status").filter({ hasText: "1 wishlist found." }).waitFor({ state: "attached" });
  const clearWishlistSearch = page.getByRole("button", { name: "Clear wishlist search" });
  await clearWishlistSearch.click();
  await assertVisible(page, "Family Gift Ideas");
  await wishlistSearch.fill("No such wishlist");
  await page.getByRole("heading", { name: "No matching wishlists" }).waitFor({ state: "visible" });
  await screenshot(page, "wishlist-no-matches.png");
  await page.getByRole("button", { name: "Clear search and filters" }).click();
  await assertVisible(page, "Family Gift Ideas");
  const familyWishlistLink = page.locator(".wishlist-card-link", { hasText: "Family Gift Ideas" });
  await familyWishlistLink.waitFor({ state: "visible" });
  if (await familyWishlistLink.getAttribute("href") !== `/wishlists/${manifest.wishlistPublicId}`) {
    throw new Error("The wishlist card did not expose its stable public route as a named link.");
  }
  await familyWishlistLink.focus();
  if (!(await familyWishlistLink.evaluate(element => element === document.activeElement))) {
    throw new Error("The wishlist card navigation link could not receive keyboard focus.");
  }
  await assertTextContrast(familyWishlistLink, "Wishlist card navigation link");
  await screenshot(page, "wishlists.png");

  for (const [label, viewport] of [
    ["desktop", { width: 1440, height: 1000 }],
    ["tablet", { width: 900, height: 1000 }],
    ["mobile", { width: 390, height: 844 }]
  ]) {
    await page.setViewportSize(viewport);
    await verifyWishlistCardNavigation(page, manifest, visitedRoutes, `wishlist-cards-${label}`);
    await assertNoHorizontalScroll(page, `Wishlist cards at ${label} width`);
  }
  await page.setViewportSize({ width: 1440, height: 1000 });

  const ownTab = page.getByRole("tab", { name: "My wishlists" });
  const friendsTab = page.getByRole("tab", { name: "Friends' wishlists" });
  if (await ownTab.getAttribute("tabindex") !== "0" ||
      await friendsTab.getAttribute("tabindex") !== "-1") {
    throw new Error("Only the selected wishlist tab should be in the tab order.");
  }
  await ownTab.focus();
  await page.keyboard.press("ArrowRight");
  await page.waitForFunction(() => {
    const tab = document.querySelector("#friends-wishlists-tab");
    return tab?.getAttribute("aria-selected") === "true" &&
      tab.getAttribute("tabindex") === "0" && document.activeElement === tab;
  });
  await page.getByRole("heading", { name: "Shared with you" }).waitFor({ state: "visible" });
  await page.getByRole("link", { name: "Manage friends" }).waitFor({ state: "visible" });
  await assertVisible(page, "Jordan's Favorites");
  if (await page.locator("#friends-wishlists-panel").getAttribute("aria-busy") !== "false") {
    throw new Error("The loaded friends' wishlist panel remained marked as busy.");
  }
  if (!(await friendsTab.evaluate(element => element === document.activeElement))) {
    throw new Error(`Friends' tab lost focus after loading: ${await page.evaluate(() => document.activeElement?.id)}.`);
  }
  await page.setViewportSize({ width: 1440, height: 400 });
  await page.evaluate(() => window.scrollTo(0, 120));
  await friendsTab.focus();
  const tabScrollPosition = await page.evaluate(() => window.scrollY);
  if (tabScrollPosition === 0) {
    throw new Error("Wishlist tab scroll test needs a scrolled page.");
  }
  await page.keyboard.press("Home");
  await page.waitForFunction(() => {
    const tab = document.querySelector("#my-wishlists-tab");
    return tab?.getAttribute("aria-selected") === "true" && document.activeElement === tab;
  });
  if (await page.evaluate(() => window.scrollY) !== tabScrollPosition) {
    throw new Error("Home scrolled the page while switching wishlist tabs.");
  }
  await page.keyboard.press("End");
  await page.waitForFunction(() => {
    const tab = document.querySelector("#friends-wishlists-tab");
    return tab?.getAttribute("aria-selected") === "true" && document.activeElement === tab;
  });
  if (await page.evaluate(() => window.scrollY) !== tabScrollPosition) {
    throw new Error("End scrolled the page while switching wishlist tabs.");
  }
  await page.keyboard.press("ArrowLeft");
  await page.waitForFunction(() => {
    const tab = document.querySelector("#my-wishlists-tab");
    return tab?.getAttribute("aria-selected") === "true" && document.activeElement === tab;
  });
  if (await page.evaluate(() => window.scrollY) !== tabScrollPosition) {
    throw new Error("ArrowLeft scrolled the page while switching wishlist tabs.");
  }
  await page.keyboard.press("ArrowRight");
  await page.waitForFunction(() => document.activeElement?.id === "friends-wishlists-tab");
  if (await page.evaluate(() => window.scrollY) !== tabScrollPosition) {
    throw new Error("ArrowRight scrolled the page while switching wishlist tabs.");
  }
  await page.keyboard.press("Home");
  await page.waitForFunction(() => document.activeElement?.id === "my-wishlists-tab");
  await page.keyboard.press("Tab");
  if (!(await page.locator("#my-wishlists-panel").evaluate(element => element === document.activeElement))) {
    throw new Error("Tab did not move focus from the selected wishlist tab into its panel.");
  }
  await page.setViewportSize({ width: 1440, height: 1000 });

  await visit(page, `/wishlists/${manifest.wishlistPublicId}`, "Family Gift Ideas", visitedRoutes);
  await assertVisible(page, "Noise-Cancelling Headphones");
  await assertVisible(page, "Cast-Iron Dutch Oven");
  await assertVisible(page, "National Park Pass");
  await assertVisible(page, "$249.99");
  await assertVisible(page, "3");
  const itemSearch = page.getByRole("searchbox", { name: "Search wishlist items" });
  if (await itemSearch.getAttribute("aria-controls") !== "wishlist-items") {
    throw new Error("Wishlist search does not identify the item results it filters.");
  }
  await page.locator(".view-toggle button:enabled").first().waitFor({ state: "visible" });
  await itemSearch.fill("Dutch Oven");
  await page.getByRole("status").filter({ hasText: "1 of 3 wishlist items shown." })
    .waitFor({ state: "attached" });
  await page.getByRole("heading", { name: "Showing a filtered view" }).waitFor({ state: "visible" });
  await page.getByRole("button", { name: "Remove search filter" }).click();
  await page.getByRole("button", { name: "Clear wishlist item search" }).waitFor({ state: "detached" });
  const longSearchTerm = "unbroken-product-identifier-abcdefghijklmnopqrstuvwxyz-0123456789-abcdefghijklmnopqrstuvwxyz";
  await page.setViewportSize({ width: 390, height: 844 });
  await itemSearch.fill(longSearchTerm);
  await page.getByRole("heading", { name: "No matching ideas" }).waitFor({ state: "visible" });
  await assertResponsiveWidths(page, [{ width: 390, height: 844 }]);
  await page.getByRole("button", { name: "Show all ideas" }).click();
  await page.setViewportSize({ width: 1440, height: 1000 });

  const filtersButton = page.getByRole("button", { name: "Filters", exact: true });
  await filtersButton.click();
  await page.getByRole("button", { name: "Filters", exact: true, expanded: true })
    .waitFor({ state: "visible" });
  await verifyCompactFilters(page);
  const highPriorityFilter = page.locator("#wishlist-filters").getByRole("button", { name: "High" });
  await highPriorityFilter.click();
  await page.locator("#wishlist-filters").getByRole("button", { name: "High", pressed: true })
    .waitFor({ state: "visible" });
  await page.getByRole("button", { name: "Remove priority filter" }).click();
  await page.locator("#wishlist-filters").getByRole("button", { name: "High", pressed: false })
    .waitFor({ state: "visible" });
  await highPriorityFilter.click();
  const priceSort = page.getByRole("button", { name: "Price" });
  await priceSort.click();
  await page.getByRole("button", { name: "Price", pressed: true })
    .waitFor({ state: "visible" });
  await page.getByRole("button", { name: "Clear all", exact: true }).click();
  await page.getByRole("button", { name: "Owner order" }).click();
  await page.getByRole("button", { name: "Owner order", pressed: true })
    .waitFor({ state: "visible" });

  const markMostWanted = page.getByRole("button", {
    name: "Mark Noise-Cancelling Headphones as most wanted"
  });
  await markMostWanted.click();
  await page.getByRole("alert")
    .filter({ hasText: "Noise-Cancelling Headphones marked as most wanted." })
    .waitFor({ state: "visible" });
  await page.getByText("Most wanted", { exact: true }).first().waitFor({ state: "visible" });

  const moveParkPassUp = page.getByRole("button", { name: "Move National Park Pass up" });
  await moveParkPassUp.focus();
  await page.keyboard.press("Enter");
  await page.getByRole("alert")
    .filter({ hasText: "National Park Pass moved up." })
    .waitFor({ state: "visible" });

  let rankedItemsResponse = await context.request.get(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items`
  );
  if (!rankedItemsResponse.ok()) {
    throw new Error(`Pinned wishlist item API returned ${rankedItemsResponse.status()}.`);
  }
  let rankedItems = await rankedItemsResponse.json();
  if (!rankedItems[0]?.isPinned ||
      rankedItems.map(item => item.name).join("|") !==
        "Noise-Cancelling Headphones|National Park Pass|Cast-Iron Dutch Oven") {
    throw new Error("The owner order did not preserve a pin and keyboard move.");
  }

  const productLink = page.getByRole("link", {
    name: "View Noise-Cancelling Headphones product (opens in a new tab)"
  });
  await productLink.waitFor({ state: "visible" });
  if (await productLink.getAttribute("target") !== "_blank" ||
      await productLink.getAttribute("rel") !== "noopener noreferrer") {
    throw new Error("Product links must safely open in a new tab.");
  }
  const listView = page.getByRole("button", { name: "List view" });
  await listView.click();
  await page.getByRole("button", { name: "List view", pressed: true })
    .waitFor({ state: "visible" });
  await page.getByRole("link", {
    name: "View Noise-Cancelling Headphones product (opens in a new tab)"
  }).waitFor({ state: "visible" });
  const moveDutchOvenUp = page.getByRole("button", { name: "Move Cast-Iron Dutch Oven up" });
  await moveDutchOvenUp.focus();
  await page.keyboard.press(" ");
  await page.getByRole("alert")
    .filter({ hasText: "Cast-Iron Dutch Oven moved up." })
    .waitFor({ state: "visible" });
  rankedItemsResponse = await context.request.get(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items`
  );
  rankedItems = await rankedItemsResponse.json();
  if (rankedItems.map(item => item.name).join("|") !==
      "Noise-Cancelling Headphones|Cast-Iron Dutch Oven|National Park Pass") {
    throw new Error("The list-view keyboard move did not persist the owner order.");
  }
  const gridView = page.getByRole("button", { name: "Grid view" });
  await gridView.click();
  await page.getByRole("button", { name: "Grid view", pressed: true })
    .waitFor({ state: "visible" });
  await filtersButton.click();
  await page.getByRole("button", { name: "Filters", exact: true, expanded: false })
    .waitFor({ state: "visible" });
  await page.locator(".items-grid").screenshot({
    path: path.join(walkthroughDirectory, "wishlist-ranking.png")
  });
  await screenshot(page, "wishlist-details.png");
  await screenshot(page, "readme-wishlist.png", false);
  await page.setViewportSize({ width: 900, height: 1000 });
  if (await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth)) {
    throw new Error("Tablet wishlist has horizontal overflow.");
  }
  await screenshot(page, "wishlist-tablet.png");
  await page.setViewportSize({ width: 1440, height: 1000 });
  const addItemButton = page.getByRole("button", { name: "Add item" }).first();
  await addItemButton.click();
  const itemDialog = page.getByRole("dialog", { name: "Add item" });
  await itemDialog.waitFor({ state: "visible" });
  const modalProductUrl = itemDialog.getByLabel("Product URL");
  const productUrlFocused = await page.waitForFunction(
    () => document.activeElement?.id === "product-url-import-modal",
    null, { timeout: 5000 }).then(() => true, () => false);
  if (!productUrlFocused) {
    throw new Error("The item dialog did not initially focus the product URL field.");
  }
  await verifyCompactItemDialog(page, itemDialog);
  if (!(await addItemButton.evaluate(element => element.closest("[inert]") !== null))) {
    throw new Error("The item dialog did not make background content inert.");
  }
  if (await modalProductUrl.getAttribute("aria-describedby") !== "product-url-import-modal-help") {
    throw new Error("The item dialog product URL is not connected to its help text.");
  }
  if (!(await itemDialog.getByRole("button", { name: "Import" }).isDisabled())) {
    throw new Error("The item dialog allows an empty product URL import.");
  }
  await modalProductUrl.fill("not-a-web-address");
  await itemDialog.getByRole("button", { name: "Import" }).click();
  await itemDialog.getByRole("alert")
    .filter({ hasText: "Enter a complete product link that starts with http:// or https://." })
    .waitFor({ state: "visible" });
  if (await modalProductUrl.inputValue() !== "not-a-web-address") {
    throw new Error("The item dialog discarded a product URL that needs correction.");
  }
  await itemDialog.getByLabel("Name").fill("Handmade Tea Infuser");
  await itemDialog.getByLabel("Description").fill("Fine mesh infuser with a resting tray");
  await itemDialog.getByLabel("Estimated price").fill("24.50");
  await itemDialog.getByLabel("Product Link").fill("https://example.com/gift");
  await screenshot(page, "wishlist-item-dialog.png", false);
  const itemDialogPrimary = itemDialog.getByTestId("add-item-primary");
  if ((await itemDialogPrimary.innerText()).trim() !== "Add and add another") {
    throw new Error("A new browser did not default the item dialog to Add and add another.");
  }
  const addOptions = itemDialog.getByRole("button", { name: "More add options" });
  await addOptions.click();
  const menuReady = await page.waitForFunction(() => {
    const option = document.querySelector('[data-testid="add-item-alternate"]');
    const toggle = document.querySelector('[data-split-toggle][aria-expanded="true"]');
    return Boolean(option && toggle && option === document.activeElement);
  }, null, { timeout: 5000 }).then(() => true, () => false);
  if (!menuReady) {
    throw new Error("Opening the add-item menu did not expose its state and focus its option.");
  }
  await itemDialog.locator("[data-split-action]").evaluate(element =>
    Promise.all(element.getAnimations({ subtree: true }).map(animation => animation.finished)));
  await screenshot(page, "wishlist-item-add-menu.png", false);
  // Escape must dismiss only the menu even after focus moves to the dialog's close button.
  await itemDialog.locator(".btn-close").focus();
  await page.keyboard.press("Escape");
  await itemDialog.getByTestId("add-item-alternate").waitFor({ state: "detached" });
  if (!(await itemDialog.isVisible()) ||
      !(await addOptions.evaluate(element => element === document.activeElement))) {
    throw new Error("Escape in the add-item menu did not close only the menu and return focus to its toggle.");
  }
  await chooseAddAction(itemDialog, "Add item");
  await itemDialog.waitFor({ state: "detached" });
  await page.getByRole("alert")
    .filter({ hasText: "Handmade Tea Infuser added to the wishlist." })
    .waitFor({ state: "visible" });
  await assertVisible(page, "Handmade Tea Infuser");
  const addedProductLink = page.getByRole("link", {
    name: "View Handmade Tea Infuser product (opens in a new tab)"
  });
  if (await addedProductLink.getAttribute("href") !== "https://example.com/gift") {
    throw new Error("The item dialog did not persist the entered product URL.");
  }
  await screenshot(page, "wishlist-item-added.png");
  if (!(await addItemButton.evaluate(element => element === document.activeElement))) {
    throw new Error("Closing the item dialog did not restore focus to its opener.");
  }
  const deleteAddedItem = page.getByRole("button", { name: "Delete Handmade Tea Infuser" });
  await deleteAddedItem.click();
  const itemDeleteDialog = page.getByRole("dialog", { name: "Delete item" });
  await itemDeleteDialog.waitFor({ state: "visible" });
  if (!(await deleteAddedItem.evaluate(element => element.closest("[inert]") !== null))) {
    throw new Error("The item delete dialog did not make background content inert.");
  }
  if (!(await itemDeleteDialog.getByRole("button", { name: "Keep item" })
    .evaluate(element => element === document.activeElement))) {
    throw new Error("The item delete dialog did not focus its safe action.");
  }
  await screenshot(page, "wishlist-item-delete-dialog.png", false);
  await itemDeleteDialog.getByRole("button", { name: "Keep item" }).click();
  await itemDeleteDialog.waitFor({ state: "detached" });
  if (!(await deleteAddedItem.evaluate(element => element === document.activeElement))) {
    throw new Error("Cancelling item deletion did not restore focus to its opener.");
  }
  await deleteAddedItem.click();
  await itemDeleteDialog.getByRole("button", { name: "Delete item" }).click();
  await itemDeleteDialog.waitFor({ state: "detached" });
  await page.getByRole("alert")
    .filter({ hasText: "Handmade Tea Infuser deleted." })
    .waitFor({ state: "visible" });
  if (await page.getByText("Handmade Tea Infuser", { exact: true }).count() !== 0) {
    throw new Error("The deleted item remained visible in the wishlist.");
  }

  // Capture several ideas in one visit, and be told when a filter hides a new idea.
  const batchNames = ["Batch capture idea one", "Batch capture idea two"];
  await addItemButton.click();
  const batchDialog = page.getByRole("dialog", { name: "Add item" });
  await batchDialog.waitFor({ state: "visible" });
  await batchDialog.locator('[data-testid="add-item-primary"]:not([disabled])').filter({ hasText: "Add item" })
    .waitFor({ state: "visible" })
    .catch(() => {
      throw new Error("The item dialog did not remember Add item as the last choice.");
    });
  await batchDialog.getByLabel("Name").fill(batchNames[0]);
  await batchDialog.getByLabel("Estimated price").fill("-1");
  await chooseAddAction(batchDialog, "Add and add another");
  await batchDialog.getByRole("alert")
    .filter({ hasText: "Estimated price can't be negative." })
    .waitFor({ state: "visible" });
  await batchDialog.getByLabel("Estimated price").fill("12.00");
  await chooseAddAction(batchDialog, "Add and add another");
  await batchDialog.getByTestId("added-another-note")
    .filter({ hasText: `${batchNames[0]} was added.` })
    .waitFor({ state: "visible" });
  if (await batchDialog.getByLabel("Name").inputValue() !== "" ||
      await batchDialog.getByLabel("Estimated price").inputValue() !== "") {
    throw new Error("Add and add another did not clear the form for the next idea.");
  }
  if (!(await batchDialog.getByLabel("Product URL").evaluate(element => element === document.activeElement))) {
    throw new Error("Add and add another did not return focus to the product URL field.");
  }
  await screenshot(page, "wishlist-add-another.png", false);
  await batchDialog.getByLabel("Name").fill(batchNames[1]);
  await chooseAddAction(batchDialog, "Add item");
  await batchDialog.waitFor({ state: "detached" });
  for (const batchName of batchNames) {
    await assertVisible(page, batchName);
  }
  const batchItemsResponse = await context.request.get(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items`
  );
  const batchItems = await batchItemsResponse.json();
  for (const batchName of batchNames) {
    if (batchItems.filter(item => item.name === batchName).length !== 1) {
      throw new Error(`${batchName} was not saved exactly once.`);
    }
  }

  const batchSearch = page.getByRole("searchbox", { name: "Search wishlist items" });
  await batchSearch.fill(`  ${batchNames[0]}  `);
  await page.getByText(batchNames[1], { exact: true }).waitFor({ state: "detached" });
  await assertVisible(page, batchNames[0]);
  await batchSearch.press("Escape");
  if (await batchSearch.inputValue() !== "") {
    throw new Error("Pressing Escape did not clear the wishlist search.");
  }
  await assertVisible(page, batchNames[1]);
  await batchSearch.fill(`  ${batchNames[0]}  `);
  await page.getByText(batchNames[1], { exact: true }).waitFor({ state: "detached" });
  const hiddenIdeaName = "Hidden by filter idea";
  await addItemButton.click();
  const hiddenDialog = page.getByRole("dialog", { name: "Add item" });
  await hiddenDialog.waitFor({ state: "visible" });
  await hiddenDialog.getByLabel("Name").fill(hiddenIdeaName);
  await chooseAddAction(hiddenDialog, "Add item");
  await hiddenDialog.waitFor({ state: "detached" });
  const hiddenNotice = page.getByRole("alert")
    .filter({ hasText: `${hiddenIdeaName} added to the wishlist. It isn't shown because of your current filters.` });
  await hiddenNotice.waitFor({ state: "visible" });
  await hiddenNotice.getByRole("button", { name: "Show all ideas" }).click();
  await assertVisible(page, hiddenIdeaName);
  await hiddenNotice.waitFor({ state: "detached" });
  await batchSearch.fill("");

  for (const cleanupName of [...batchNames, hiddenIdeaName]) {
    await page.getByRole("button", { name: `Delete ${cleanupName}` }).click();
    const cleanupDialog = page.getByRole("dialog", { name: "Delete item" });
    await cleanupDialog.getByRole("button", { name: "Delete item" }).click();
    await cleanupDialog.waitFor({ state: "detached" });
    await page.getByText(cleanupName, { exact: true }).waitFor({ state: "detached" });
  }

  const concurrentDeleteItemName = "Concurrent delete verification item";
  const concurrentDeleteItemResponse = await context.request.post(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items`,
    {
      data: {
        publicId: "e2e-concurrent-delete-item",
        name: concurrentDeleteItemName,
        description: "Synthetic item for PostgreSQL deletion verification"
      }
    }
  );
  if (!concurrentDeleteItemResponse.ok()) {
    throw new Error(
      `Concurrent-delete fixture creation returned ${concurrentDeleteItemResponse.status()}.`
    );
  }
  const concurrentDeleteLocation = concurrentDeleteItemResponse.headers().location;
  const concurrentDeleteItemId = Number(
    concurrentDeleteLocation?.split("/").filter(Boolean).at(-1)
  );
  if (!Number.isInteger(concurrentDeleteItemId)) {
    throw new Error("Concurrent-delete fixture creation did not return an item identifier.");
  }
  const concurrentDeleteItemUrl =
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items/${concurrentDeleteItemId}`;
  const commentResponse = await context.request.post(`${concurrentDeleteItemUrl}/comments`, {
    data: { text: "Synthetic dependent comment" }
  });
  if (!commentResponse.ok()) {
    throw new Error(
      `Concurrent-delete comment creation returned ${commentResponse.status()}: ${await commentResponse.text()}`
    );
  }
  const shopper = await browser.newContext();
  try {
    await login(shopper, "friend", friendEmail);
    const reservationResponse = await shopper.request.post(`${concurrentDeleteItemUrl}/reserve`, {
      data: { isAnonymous: false }
    });
    if (!reservationResponse.ok()) {
      throw new Error(
        `Concurrent-delete reservation creation returned ${reservationResponse.status()}: ` +
        `${await reservationResponse.text()}`
      );
    }
    if (await reservationResponse.json() !== true) {
      throw new Error("Concurrent-delete reservation creation did not reserve the item.");
    }
  } finally {
    await shopper.close();
  }

  const concurrentDeleteResponses = await Promise.all([
    context.request.delete(concurrentDeleteItemUrl),
    context.request.delete(concurrentDeleteItemUrl)
  ]);
  for (const response of concurrentDeleteResponses) {
    if (response.status() !== 204) {
      throw new Error(`Concurrent item deletion returned ${response.status()}, expected 204.`);
    }
  }
  const retryDeleteResponse = await context.request.delete(concurrentDeleteItemUrl);
  if (retryDeleteResponse.status() !== 204) {
    throw new Error(`Repeated item deletion returned ${retryDeleteResponse.status()}, expected 204.`);
  }
  const deletedItemResponse = await context.request.get(concurrentDeleteItemUrl);
  if (deletedItemResponse.status() !== 404) {
    throw new Error(`Deleted item lookup returned ${deletedItemResponse.status()}, expected 404.`);
  }
  const activityResponse = await context.request.get(`${baseUrl}/api/activities/user?count=100`);
  if (!activityResponse.ok()) {
    throw new Error(`Owner activity verification returned ${activityResponse.status()}.`);
  }
  const activities = await activityResponse.json();
  const itemRemovedActivities = activities.filter(activity =>
    activity.activityType === "ItemRemoved" &&
    activity.description.includes(concurrentDeleteItemName)
  );
  if (itemRemovedActivities.length !== 1) {
    throw new Error(
      `Concurrent item deletion recorded ${itemRemovedActivities.length} removal activities, expected 1.`
    );
  }
  if (activities.some(activity =>
    activity.activityType === "ItemAdded" &&
    activity.description.includes(concurrentDeleteItemName))) {
    throw new Error("Personal activity still shows an added entry for a removed gift idea.");
  }
  const wishlistActivityResponse = await context.request.get(
    `${baseUrl}/api/activities/wishlist/${manifest.wishlistId}?count=100`
  );
  if (!wishlistActivityResponse.ok()) {
    throw new Error(`Wishlist activity verification returned ${wishlistActivityResponse.status()}.`);
  }
  const wishlistActivities = await wishlistActivityResponse.json();
  if (!wishlistActivities.some(activity => activity.publicId === "demo-wishlist-activity") ||
      wishlistActivities.some(activity => activity.description.includes(concurrentDeleteItemName))) {
    throw new Error("Wishlist activity did not retain active entries or exposed a removed gift idea.");
  }

  await visit(page, "/wishlists/new", "Create a wishlist", visitedRoutes);
  await assertVisible(page, "Name your list, keep it private to start, then add your first idea.");
  await page.getByRole("link", { name: "Back to wishlists" }).waitFor({ state: "visible" });
  await page.waitForTimeout(2000);
  if (await page.evaluate(() => document.activeElement?.id) !== "name") {
    throw new Error("The wishlist name field did not retain focus after interactivity started.");
  }
  await assertVisible(page, "For example, Birthday ideas or Gifts for our new home.");
  const allFriendsVisibility = page.getByRole("radio", { name: /^Share with all friends/ });
  const privateVisibility = page.getByRole("radio", { name: /^Private/ });
  if (!(await privateVisibility.isChecked())) {
    throw new Error("Private was not the default wishlist visibility.");
  }
  await screenshot(page, "create-wishlist-private-default.png");
  await privateVisibility.focus();
  const privateVisibilityFocus = await privateVisibility.evaluate(element => {
    const option = element.closest(".visibility-option");
    const styles = option ? getComputedStyle(option) : null;
    return styles ? { outlineStyle: styles.outlineStyle, outlineWidth: styles.outlineWidth } : null;
  });
  if (!privateVisibilityFocus ||
      privateVisibilityFocus.outlineStyle === "none" ||
      privateVisibilityFocus.outlineWidth === "0px") {
    throw new Error("The focused private visibility choice had no visible focus indicator.");
  }
  await allFriendsVisibility.check({ force: true });
  if (!(await allFriendsVisibility.isChecked()) || await privateVisibility.isChecked()) {
    throw new Error("Wishlist visibility choices were not mutually exclusive.");
  }
  await page.getByRole("button", { name: "Choose an icon" }).click();
  await screenshot(page, "create-wishlist.png");
  await page.getByRole("button", { name: "Wrapped gift" }).click();
  await page.locator("#name").fill("Emoji Test Wishlist");
  await page.getByRole("button", { name: "Create wishlist" }).click();
  await page.waitForURL(url =>
    url.pathname.startsWith("/wishlists/") &&
    url.pathname.endsWith("/items/new") &&
    url.searchParams.get("firstIdea") === "true"
  );
  await page.getByRole("heading", { name: "Add your first idea" }).waitFor({ state: "visible" });
  await page.getByRole("status").filter({ hasText: "Your wishlist is ready." }).waitFor({ state: "visible" });
  await screenshot(page, "first-wishlist-add-item.png");
  const createdWishlistsResponse = await context.request.get(`${baseUrl}/api/wishlists`);
  const createdWishlists = await createdWishlistsResponse.json();
  const emojiWishlist = createdWishlists.find(wishlist => wishlist.name === "Emoji Test Wishlist");
  if (emojiWishlist?.icon !== "🎁" || emojiWishlist?.isPrivate) {
    throw new Error("The selected wishlist details were not persisted.");
  }
  await visit(page, `/wishlists/${manifest.wishlistPublicId}/manage?section=event`, "Manage wishlist", visitedRoutes);
  await assertVisible(page, "Holiday Gift Exchange");
  const eventConnection = page.locator('.page-section-panel[aria-busy="false"]').filter({
    has: page.getByRole("heading", { name: "Event connection" })
  });
  await eventConnection.waitFor({ state: "visible" });
  await page.getByRole("link", { name: "View event" }).waitFor({ state: "visible" });
  await page.getByRole("navigation", { name: "Wishlist settings sections" }).getByRole("link", { name: "Sharing" }).click();
  await assertVisible(page, "Who can see this?");
  const friendAvatar = page.locator(".friend-avatar").first();
  if (await friendAvatar.isVisible()) {
    await assertTextContrast(friendAvatar, "Friend avatar initial");
  }
  await verifySpecificFriendManagement(
    page,
    manifest,
    "wishlist-management.png"
  );
  await visit(page, `/wishlists/${manifest.wishlistPublicId}/items/new`, "Add an item", visitedRoutes);
  await assertVisible(page, "Save the details you know now. You can refine this gift idea later.");
  await page.getByRole("link", { name: "Back to wishlist" }).waitFor({ state: "visible" });
  await page.getByRole("button", { name: "Cancel" }).click();
  await page.waitForURL(`${baseUrl}/wishlists/${manifest.wishlistPublicId}`);
  await visit(page, `/wishlists/${manifest.wishlistPublicId}/items/new`, "Add an item", visitedRoutes);
  await page.waitForTimeout(2000);
  const productUrl = page.getByLabel("Product URL");
  if (await page.evaluate(() => document.activeElement?.id) !== "product-url-import") {
    throw new Error("The product URL field did not retain focus after interactivity started.");
  }
  if (await productUrl.getAttribute("aria-describedby") !== "product-url-import-help") {
    throw new Error("The product URL field is not connected to its help text.");
  }
  if (!(await page.getByRole("button", { name: "Import" }).isDisabled())) {
    throw new Error("The item form allows an empty product URL import.");
  }
  await screenshot(page, "add-wishlist-item.png");
  await verifyCompactItemForm(page);
  await productUrl.fill("not-a-web-address");
  await page.getByRole("button", { name: "Import" }).click();
  await page.getByRole("alert")
    .filter({ hasText: "Enter a complete product link that starts with http:// or https://." })
    .waitFor({ state: "visible" });
  if (await productUrl.inputValue() !== "not-a-web-address") {
    throw new Error("The item form discarded an invalid product link before it could be corrected.");
  }
  await productUrl.fill("https://example.com/gift");
  await page.getByRole("button", { name: "Import" }).click({ trial: true });
  await productUrl.fill("");
  await page.getByLabel("Name").fill("Page capture idea one");
  await chooseAddAction(page, "Add and add another");
  await page.getByTestId("added-another-note")
    .filter({ hasText: "Page capture idea one was added." })
    .waitFor({ state: "visible" });
  if (await page.getByLabel("Name").inputValue() !== "") {
    throw new Error("Add and add another on the add page did not clear the form.");
  }
  await page.getByLabel("Name").fill("page capture IDEA one");
  await page.locator("#description").focus();
  await page.getByTestId("duplicate-idea-note")
    .filter({ hasText: 'This list already has "Page capture idea one".' })
    .waitFor({ state: "visible" });
  await screenshot(page, "add-item-duplicate-hint.png", false, true, '[data-testid="duplicate-idea-note"]');
  await page.setViewportSize({ width: 390, height: 844 });
  await assertNoHorizontalScroll(page, "mobile add page duplicate hint");
  await screenshot(page, "add-item-duplicate-hint-mobile.png", false, true, '[data-testid="duplicate-idea-note"]');
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.getByLabel("Name").fill("Travel Mug");
  await page.locator("#url").fill("https://www.target.com/p/travel-mug/-/A-1");
  await page.locator("#description").focus();
  await page.waitForFunction(
    () => document.getElementById("whereToBuy")?.value === "Target",
    null,
    { timeout: 5000 }
  ).catch(() => {
    throw new Error("The add page did not suggest the store from the product link.");
  });
  await chooseAddAction(page, "Add item");
  await page.waitForURL(url => url.pathname === `/wishlists/${manifest.wishlistPublicId}`);
  await assertVisible(page, "Travel Mug");
  await assertVisible(page, "Page capture idea one");
  await page.getByRole("alert").filter({ hasText: "Travel Mug was added to your list." }).waitFor({ state: "visible" });
  await screenshot(page, "added-wishlist-item.png");

  await visit(page, "/events", "Plan an exchange or a shared occasion.", visitedRoutes);
  await assertVisible(page, "Holiday Gift Exchange");
  await page.getByRole("region", { name: "Your events" }).and(page.locator('[aria-busy="false"]'))
    .waitFor({ state: "visible" });
  await page.getByRole("button", { name: "Actions for Holiday Gift Exchange" })
    .waitFor({ state: "visible" });
  await page.locator(".event-card-link", { hasText: "Holiday Gift Exchange" })
    .waitFor({ state: "visible" });
  await screenshot(page, "events.png");
  const eventTabs = page.getByRole("tablist", { name: "Events by date" });
  const upcomingEventsTab = eventTabs.getByRole("tab", { name: /^Upcoming/ });
  const pastEventsTab = eventTabs.getByRole("tab", { name: /^Past/ });
  await pastEventsTab.click();
  await page.waitForURL(url => url.pathname === "/events" && url.searchParams.get("tab") === "past");
  await page.getByRole("tabpanel", { name: /^Past/ }).waitFor({ state: "visible" });
  if (await page.locator(".event-card-link", { hasText: "Holiday Gift Exchange" }).isVisible()) {
    throw new Error("The Past events tab still showed an upcoming event.");
  }
  await screenshot(page, "events-past.png");
  await pastEventsTab.press("ArrowLeft");
  await page.waitForURL(url => url.pathname === "/events" && !url.searchParams.has("tab"));
  if (!(await upcomingEventsTab.evaluate(element => element === document.activeElement))) {
    throw new Error("Arrow-key navigation did not move focus to the Upcoming events tab.");
  }
  const homeKeyHandled = await upcomingEventsTab.evaluate(element => !element.dispatchEvent(
    new KeyboardEvent("keydown", { key: "Home", bubbles: true, cancelable: true })));
  if (!homeKeyHandled) {
    throw new Error("Home on the Events tabs kept its native page-scrolling default.");
  }
  await page.locator(".event-card-link", { hasText: "Holiday Gift Exchange" }).waitFor({ state: "visible" });

  await visit(page, `/events/${manifest.eventPublicId}`, "Holiday Gift Exchange", visitedRoutes);
  const match = page.locator(".gift-match");
  await match.getByRole("heading", { name: "Your gift exchange match" }).waitFor({ state: "visible" });
  await match.getByRole("heading", { name: "JordanDemo" }).waitFor({ state: "visible" });
  await match.getByText("Suggested budget").waitFor({ state: "visible" });
  await match.getByText("Exchange date").waitFor({ state: "visible" });
  await match.getByText("JordanDemo has 1 gift idea to explore.", { exact: true })
    .waitFor({ state: "visible" });
  await match.getByText("Your match stays private.").waitFor({ state: "visible" });
  const recipientWishlistLink = match.getByRole("link", { name: /Shop within .* budget/ });
  const recipientWishlistHref = await recipientWishlistLink.getAttribute("href");
  const recipientWishlistUrl = new URL(recipientWishlistHref ?? "", baseUrl);
  if (recipientWishlistUrl.pathname !== `/wishlists/${manifest.friendWishlistPublicId}` ||
      !recipientWishlistUrl.searchParams.has("budget")) {
    throw new Error("The gift match action did not carry the exchange budget to the recipient's wishlist.");
  }
  await recipientWishlistLink.click();
  await page.waitForURL(url =>
    url.pathname === `/wishlists/${manifest.friendWishlistPublicId}` && url.searchParams.has("budget")
  );
  await page.getByRole("heading", { name: /Shopping with a .* budget/ }).waitFor({ state: "visible" });
  const budgetFilter = page.getByRole("button", { name: "Showing within budget" });
  if (await budgetFilter.getAttribute("aria-pressed") !== "true") {
    throw new Error("The recipient wishlist did not start with its exchange budget filter enabled.");
  }
  await page.getByText("Within budget", { exact: true }).first().waitFor({ state: "visible" });
  await budgetFilter.click();
  await page.getByRole("button", { name: "Show within budget" }).waitFor({ state: "visible" });
  await page.getByRole("button", { name: "Filters", exact: true }).click();
  await page.getByRole("button", { name: "Budget fit" }).click();
  await page.getByRole("button", { name: "Budget fit", pressed: true }).waitFor({ state: "visible" });
  await screenshot(page, "wishlist-budget-filter.png");
  await page.evaluate(wishlistPublicId => {
    history.pushState({}, "", `/wishlists/${wishlistPublicId}?budget=not-a-number`);
    dispatchEvent(new PopStateEvent("popstate"));
  }, manifest.friendWishlistPublicId);
  await page.locator(".budget-guide").waitFor({ state: "detached" });
  if (await page.getByRole("button", { name: "Budget fit" }).count() !== 0) {
    throw new Error("A malformed budget query was treated as a valid budget.");
  }
  await visit(page, `/events/${manifest.eventPublicId}`, "Holiday Gift Exchange", visitedRoutes);
  await assertTextContrast(match.locator(".gift-match-name"), "Gift recipient name");
  const eventSections = page.getByRole("navigation", { name: "Event sections" });
  await screenshot(page, "event-details.png");
  await eventSections.getByRole("link", { name: "Event details", exact: true }).click();
  await assertVisible(page, "TaylorDemo");
  await eventSections.getByRole("link", { name: "My reservations" }).click();
  const refreshReservedItems = page.getByRole("button", { name: "Refresh" });
  await refreshReservedItems.click();
  await page.getByRole("status").filter({ hasText: "Reserved items refreshed. 0 items found." })
    .waitFor({ state: "attached" });
  await eventSections.getByRole("link", { name: "Wishlists", exact: true }).click();
  const eventWishlists = page.locator(".event-wishlist-manager");
  await eventWishlists.locator(".event-participant-list").waitFor({ state: "visible" });
  await screenshot(page, "event-wishlists.png", false, true, ".event-wishlist-manager");
  await page.setViewportSize({ width: 390, height: 844 });
  await screenshot(page, "event-wishlists-mobile.png", false, true, ".event-wishlist-manager");
  await page.setViewportSize({ width: 1280, height: 900 });
  await page.evaluate(() => window.scrollTo({ top: 0, left: 0, behavior: "instant" }));
  await assertResponsiveWidths(page, [
    { width: 320, height: 568 },
    { width: 768, height: 600 },
    { width: 1024, height: 768 }
  ]);
  await page.setViewportSize({ width: 900, height: 900 });
  await screenshot(page, "event-match-tablet.png");
  const recipientName = match.locator(".gift-match-name");
  const wishlistActionText = match.locator(".gift-match-action span");
  const nextStepCopy = match.locator(".gift-match-next-step p").first();
  const privacyCopy = match.locator(".gift-match-privacy span");
  const originalName = await recipientName.textContent();
  const originalActionText = await wishlistActionText.textContent();
  const originalNextStepCopy = await nextStepCopy.textContent();
  const originalPrivacyCopy = await privacyCopy.textContent();
  await recipientName.evaluate(element => {
    element.textContent = "AReallyLongGiftRecipientNameWithoutSpacesThatMustWrapOnSmallScreens";
  });
  await wishlistActionText.evaluate(element => {
    element.textContent = "View AReallyLongGiftRecipientNameWithoutSpacesThatMustWrapOnSmallScreens' wishlist";
  });
  await nextStepCopy.evaluate(element => {
    element.textContent = "AReallyLongGiftRecipientNameWithoutSpacesThatMustWrapOnSmallScreens has gift ideas.";
  });
  await privacyCopy.evaluate(element => {
    element.textContent = "AReallyLongGiftRecipientNameWithoutSpacesThatMustWrapOnSmallScreens won't see reservations.";
  });
  await assertResponsiveWidths(page, [{ width: 320, height: 568 }, { width: 768, height: 600 }]);
  await recipientName.evaluate((element, text) => { element.textContent = text; }, originalName);
  await wishlistActionText.evaluate((element, text) => { element.textContent = text; }, originalActionText);
  await nextStepCopy.evaluate((element, text) => { element.textContent = text; }, originalNextStepCopy);
  await privacyCopy.evaluate((element, text) => { element.textContent = text; }, originalPrivacyCopy);
  await page.setViewportSize({ width: 1440, height: 1000 });

  await visit(page, "/events/new", "Create an event", visitedRoutes);
  await assertVisible(page, "Plan a private gift exchange or coordinate wishlists for a celebration.");
  await page.waitForTimeout(2000);
  if (await page.evaluate(() => document.activeElement?.id) !== "name") {
    throw new Error("The event name field did not retain focus after interactivity started.");
  }
  const giftExchangeOption = page.getByRole("button", { name: /^Gift exchange/ }).first();
  if (!(await giftExchangeOption.getAttribute("class"))?.includes("event-type-option-selected")) {
    throw new Error("Gift exchange was not the default event type.");
  }
  const secretSantaStyle = page.getByRole("button", { name: /Secret Santa.*private holiday/i });
  await secretSantaStyle.click();
  await page.locator("#name").waitFor({
    state: "visible"
  });
  await page.waitForFunction(() =>
    document.querySelector("#name")?.getAttribute("placeholder") === "e.g. Family Secret Santa 2026"
  );
  await page.getByRole("button", { name: /Gift exchange.*Flexible/i }).click();
  await page.waitForFunction(() =>
    document.querySelector("#name")?.getAttribute("placeholder") === "e.g. Summer cabin gift swap"
  );
  await screenshot(page, "create-event.png");
  await verifyCompactEventForm(page);
  if (await page.getByText("Step 1 of 3").count() !== 0) {
    throw new Error("The create event page still shows a step counter for a single-step form.");
  }
  if (await page.getByRole("link", { name: "Back to events" }).getAttribute("href") !== "/events") {
    throw new Error("Back to events was not a link.");
  }
  await page.locator("#budget").fill("-5");
  await page.getByRole("button", { name: "Create and invite people" }).click();
  await page.getByText("Enter a budget of $0 or more, or leave it blank.").waitFor({ state: "visible" });
  await page.getByText("Give your event a name.").waitFor({ state: "visible" });
  if (!new URL(page.url()).pathname.endsWith("/events/new")) {
    throw new Error("An invalid event form navigated away instead of showing inline errors.");
  }
  await page.locator("#budget").fill("50");
  await page.locator("#name").fill("Neighborhood Gift Exchange");
  await page.getByRole("button", { name: "Create and invite people" }).click();
  await page.waitForURL(url => /^\/events\/(?!new$)[^/]+$/.test(url.pathname));
  const createdEventPublicId = new URL(page.url()).pathname.split("/").filter(Boolean).at(-1);
  if (!createdEventPublicId) {
    throw new Error("The created event URL did not include a public identifier.");
  }
  await assertVisible(page, "Ready the exchange");
  await assertVisible(page, "Invite your group");
  await assertVisible(page, "Add your wishlist");
  await assertVisible(page, "Make assignments");
  await page.getByRole("link", { name: "Manage draw", exact: true }).click();
  await page.locator('.pairing-rules[aria-busy="false"]').getByRole("button", {
    name: "Add exclusion rule"
  }).and(page.locator("button:enabled")).waitFor({ state: "visible" });
  await page.getByRole("link", { name: "Exchange setup", exact: true }).click();
  await page.locator(".gift-exchange-setup").waitFor({ state: "visible" });
  await screenshot(page, "secret-santa-setup.png");
  await screenshot(page, "readme-exchange.png", false);
  await assertResponsiveWidths(page, [
    { width: 320, height: 568 },
    { width: 768, height: 500 },
    { width: 1024, height: 600 }
  ]);
  await page.setViewportSize({ width: 390, height: 700 });
  const setupSteps = page.locator(".gift-exchange-setup");
  await assertMinimumTouchTarget(
    setupSteps.getByRole("link", { name: "Edit" }),
    "Mobile gift exchange edit action"
  );
  await assertMinimumTouchTarget(
    setupSteps.getByRole("link", { name: "Invite people" }),
    "Mobile gift exchange invitation action"
  );
  await screenshot(page, "secret-santa-setup-mobile.png");
  for (const [label, fragment] of [
    ["Invite people", "event-invitations"],
    ["Add wishlist", "event-wishlists"],
    ["Review lists", "event-wishlists"],
    ["Go to draw", "gift-exchange"]
  ]) {
    await setupSteps.getByRole("link", { name: label, exact: true }).click();
    await page.waitForURL(`${baseUrl}/events/${createdEventPublicId}?section=${fragment}`);
    await setupSteps.waitFor({ state: "hidden" });
    const target = page.locator(`#${fragment}`);
    await target.waitFor({ state: "visible" });
    if (label === "Invite people") {
      await target.scrollIntoViewIfNeeded();
      await page.waitForTimeout(500);
      await page.screenshot({ path: path.join(walkthroughDirectory, "event-invite-shortcut-mobile.png") });
    }
    await page.getByRole("link", { name: "Exchange setup", exact: true }).click();
  }
  await page.setViewportSize({ width: 1440, height: 1000 });

  await setupSteps.getByRole("link", { name: "Invite people", exact: true }).click();
  await page.waitForURL(`${baseUrl}/events/${createdEventPublicId}?section=event-invitations`);
  await page.locator("#event-invitations").scrollIntoViewIfNeeded();
  await page.waitForTimeout(500);
  await page.screenshot({ path: path.join(walkthroughDirectory, "event-invite-shortcut-desktop.png") });
  await page.waitForFunction(() => document.activeElement?.id === "emailInput");
  if (await page.getByTestId("run-again").count() !== 0) {
    throw new Error("A brand-new event offered to run it again.");
  }
  await assertVisible(page, "Paste as many addresses as you need");
  const composer = page.locator(".invite-composer");
  if (await composer.getAttribute("aria-busy") !== "false") {
    throw new Error("The idle invitation composer remained marked as busy.");
  }
  const inviteStamp = Date.now();
  const inviteAddresses = ["one", "two", "three", "grandma.jo"].map(name => `${name}-${inviteStamp}@example.test`);
  await page.locator("#emailInput").fill(inviteAddresses.join(", "));
  await assertVisible(page, "Send 4 invitations");
  await screenshot(page, "invitation-composer.png", false);
  await page.getByRole("button", { name: "Send 4 invitations" }).click();
  const progress = page.getByTestId("invite-progress");
  if (await progress.isVisible().catch(() => false) ||
      await progress.waitFor({ state: "visible", timeout: 1500 }).then(() => true).catch(() => false)) {
    await page.screenshot({ path: path.join(walkthroughDirectory, "invitation-progress.png") });
  }
  await page.getByRole("status").filter({ hasText: "4 invitations sent." }).waitFor({ state: "visible" });
  if (await composer.getAttribute("aria-busy") !== "false") {
    throw new Error("The invitation composer stayed busy after sending.");
  }
  const invitationList = page.locator("#event-invitations-list");
  await invitationList.getByText(inviteAddresses[3]).first().waitFor({ state: "visible" });
  await assertVisible(page, "Only accepted people are included in the draw.");
  const firstInvitation = invitationList.locator(".list-group-item").filter({ hasText: inviteAddresses[0] });
  const invitationActions = firstInvitation.locator(".invitation-actions-disclosure");
  const moreActions = invitationActions.locator("summary");
  const firstSecondaryAction = invitationActions.locator(".invitation-actions-menu button").first();
  await assertMinimumTouchTarget(moreActions, "Invitation more actions");
  if (await firstSecondaryAction.isVisible()) {
    throw new Error("Secondary invitation actions were visible before opening their disclosure.");
  }
  await moreActions.click();
  await firstSecondaryAction.waitFor({ state: "visible" });
  await moreActions.click();
  await firstSecondaryAction.waitFor({ state: "hidden" });
  await page.getByRole("button", { name: `Mark ${inviteAddresses[3]} as accepted` }).click();
  const acceptDialog = page.getByRole("dialog", { name: "Mark as accepted" });
  await acceptDialog.waitFor({ state: "visible" });
  const acceptName = acceptDialog.getByLabel("Name to show the group");
  if (await acceptName.inputValue() !== "Grandma Jo") {
    throw new Error(`The organizer acceptance did not suggest a name: ${await acceptName.inputValue()}`);
  }
  await screenshot(page, "invitation-mark-accepted.png", false);
  await acceptName.fill("");
  await acceptDialog.locator("button[type=submit][disabled]").waitFor({ state: "attached", timeout: 5000 })
    .catch(() => { throw new Error("Organizer acceptance allowed an empty display name."); });
  await acceptName.fill("Grandma Jo");
  await acceptDialog.getByRole("button", { name: "Mark as accepted" }).click();
  await page.getByRole("status").filter({ hasText: "Grandma Jo is in." }).waitFor({ state: "visible" });
  await acceptDialog.waitFor({ state: "hidden" });
  await invitationList.getByText("Grandma Jo", { exact: true }).waitFor({ state: "visible" });
  await page.getByRole("link", { name: "Exchange setup", exact: true }).click();
  await page.locator(".gift-exchange-setup").getByText(/2 people accepted/).first().waitFor({ state: "visible" });
  await page.getByRole("navigation", { name: "Event sections" }).getByRole("link", { name: "Invitations" }).click();
  await page.locator("#event-invitations").scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(walkthroughDirectory, "invitation-accepted-by-organizer.png") });
  const invitationFilters = page.locator(".invitation-filters");
  await invitationFilters.scrollIntoViewIfNeeded();
  const desktopFilterColumns = await invitationFilters.evaluate(element =>
    getComputedStyle(element).gridTemplateColumns.split(" ").length
  );
  if (desktopFilterColumns !== 4) {
    throw new Error(`Invitation filters rendered ${desktopFilterColumns} desktop columns, expected 4.`);
  }
  await page.screenshot({ path: path.join(walkthroughDirectory, "event-invitation-filters-desktop.png") });
  await page.setViewportSize({ width: 390, height: 844 });
  await assertNoHorizontalScroll(page, "event invitations");
  await invitationFilters.scrollIntoViewIfNeeded();
  const mobileFilterColumns = await invitationFilters.evaluate(element =>
    getComputedStyle(element).gridTemplateColumns.split(" ").length
  );
  if (mobileFilterColumns !== 2) {
    throw new Error(`Invitation filters rendered ${mobileFilterColumns} mobile columns, expected 2.`);
  }
  await page.screenshot({ path: path.join(walkthroughDirectory, "event-invitation-filters-mobile.png") });
  await page.locator("#event-invitations").scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(walkthroughDirectory, "invitation-composer-mobile.png") });
  await page.setViewportSize({ width: 1440, height: 1000 });

  const friendsResponse = await context.request.get(`${baseUrl}/api/friends`);
  if (!friendsResponse.ok()) {
    throw new Error(`Owner friends returned ${friendsResponse.status()}.`);
  }
  const friends = await friendsResponse.json();
  const removableFriend = friends.find(friend => friend.userName === "JordanDemo") ?? friends[0];
  if (!removableFriend?.id) {
    throw new Error("Participant-removal verification requires a seeded friend.");
  }
  const existingFriendInvite = await context.request.post(
    `${baseUrl}/api/friends/invite?email=${encodeURIComponent("playwright-friend@openwish.local")}`
  );
  if (existingFriendInvite.status() !== 409) {
    throw new Error(`Inviting an existing friend returned ${existingFriendInvite.status()}, expected 409.`);
  }
  const participantResponse = await context.request.post(
    `${baseUrl}/api/events/${createdEventPublicId}/users`,
    { data: { userId: removableFriend.id, role: "Participant" } }
  );
  if (!participantResponse.ok()) {
    throw new Error(`Created event participant setup returned ${participantResponse.status()}.`);
  }

  await visit(page, `/events/${createdEventPublicId}/manage`, "Manage Event", visitedRoutes);
  await page.getByRole("link", { name: "Participants", exact: true }).waitFor();
  await page.waitForFunction(() =>
    document.querySelector(".event-invitations")?.getAttribute("aria-busy") === "false"
  );
  if (await page.locator(".event-invitations").getAttribute("aria-busy") !== "false") {
    throw new Error("Loaded event invitations remained marked as busy.");
  }
  await page.getByRole("button", { name: "Save changes" }).click();
  await page.getByRole("status").filter({ hasText: "Event changes saved." })
    .waitFor({ state: "visible" });
  await page.getByRole("link", { name: "Participants", exact: true }).click();
  const removeEventParticipant = page.getByRole("button", { name: /Remove .* from event/ }).first();
  await removeEventParticipant.click();
  const participantRemovalDialog = page.getByRole("dialog", { name: "Remove participant" });
  await participantRemovalDialog.getByText("They will lose access to the event").waitFor({ state: "visible" });
  await screenshot(page, "event-participant-removal.png", false);
  await participantRemovalDialog.getByRole("button", { name: "Remove participant" }).click();
  await page.getByRole("status").filter({ hasText: "JordanDemo was removed from the event." })
    .waitFor({ state: "visible" });
  await page.getByRole("button", { name: "Remove JordanDemo from event" }).waitFor({ state: "detached" });
  await page.locator(".event-invitations").getByText("JordanDemo", { exact: true })
    .waitFor({ state: "detached" });
  await screenshot(page, "event-management.png");

  await visit(page, "/friends", "Connect with friends", visitedRoutes);
  const friendSections = page.getByRole("navigation", { name: "Friends sections" });
  await friendSections.locator('[aria-current="page"]').filter({ hasText: "My friends" }).waitFor();
  await assertVisible(page, "JordanDemo");
  await assertVisible(page, "CaseyDemo");
  await page.getByRole("button", { name: "Remove JordanDemo from friends" }).waitFor({ state: "visible" });
  await screenshot(page, "friends.png");
  await friendSections.getByRole("link", { name: "Invite friends" }).click();
  const friendInvites = page.getByLabel("Email addresses");
  if (await page.locator(".friend-search").getAttribute("aria-busy") !== "false") {
    throw new Error("The idle friend invitation form remained marked as busy.");
  }
  if (await friendInvites.getAttribute("aria-describedby") !== "emailInvitesHelp") {
    throw new Error("Friend invitation guidance is not connected to its field.");
  }
  const sendInvitations = page.getByRole("button", { name: "Send invitations" });
  if (!(await sendInvitations.isDisabled())) {
    throw new Error("Friend invitations can be submitted without an email address.");
  }
  const friendList = page.locator(".friend-list");
  if (await friendList.getAttribute("aria-busy") !== "false") {
    throw new Error("The loaded friend list remained marked as busy.");
  }
  await friendList.waitFor({ state: "hidden" });
  await friendSections.getByRole("link", { name: "Requests" }).click();
  const acceptTaylorRequest = page.getByRole("button", {
    name: "Accept friend request from TaylorDemo"
  });
  await page.getByRole("heading", { name: "Friend requests (1)" }).waitFor({ state: "visible" });
  await acceptTaylorRequest.click();
  await page.getByRole("heading", { name: "Friend requests", exact: true }).waitFor({ state: "visible" });
  await page.getByRole("status").filter({ hasText: "TaylorDemo is now your friend." })
    .waitFor({ state: "attached" });
  await page.getByRole("link", { name: "View their lists" }).waitFor({ state: "visible" });
  await screenshot(page, "friend-requests.png");
  await friendSections.getByRole("link", { name: "My friends" }).click();
  await page.getByRole("link", { name: "View wishlists shared by TaylorDemo" }).waitFor({ state: "visible" });
  await friendSections.getByRole("link", { name: "Invite friends" }).click();
  await friendInvites.fill("not-an-email, new-friend@example.com");
  await friendInvites.press("Control+Enter");
  await page.getByRole("alert").filter({ hasText: "\"not-an-email\" is not a valid email address" })
    .waitFor({ state: "visible" });
  await friendInvites.fill("new-friend@example.com");
  await sendInvitations.click({ trial: true });
  const pendingInvitesResponse = await context.request.get(`${baseUrl}/api/friends/pending-invites`);
  if (!pendingInvitesResponse.ok()) {
    throw new Error(`Pending invitations returned ${pendingInvitesResponse.status()}.`);
  }
  const pendingInvites = await pendingInvitesResponse.json();
  if (!Array.isArray(pendingInvites)) {
    throw new Error("Pending email invitations did not return a list.");
  }
  await friendSections.getByRole("link", { name: "My friends" }).click();
  const jordanLists = page.getByRole("link", { name: "View wishlists shared by JordanDemo" });
  await jordanLists.waitFor({ state: "visible" });
  await jordanLists.click();
  await page.waitForURL(/\/wishlists\?tab=friends&owner=JordanDemo/);
  await page.getByText("Showing lists from").waitFor({ state: "visible" });
  await assertVisible(page, "Jordan's Favorites");
  const sharedSearch = page.getByRole("searchbox", { name: "Search shared wishlists" });
  await sharedSearch.fill("zzz-no-such-list");
  await page.getByText("No shared wishlists match").waitFor({ state: "visible" });
  await page.getByRole("button", { name: "Clear filters" }).click();
  await assertVisible(page, "Jordan's Favorites");
  await screenshot(page, "friend-lists.png");
  await page.getByRole("link", { name: "Wishlists", exact: true }).first().click();
  await page.waitForURL(/\/wishlists$/);
  await page.getByRole("tab", { name: "My wishlists", selected: true }).waitFor({ state: "visible" });
  await page.getByText("Showing lists from").waitFor({ state: "detached" });
  await visit(page, "/friends", "Connect with friends", visitedRoutes);

  const notificationBell = page.locator(".notification-bell");
  await notificationBell.click();
  await page.getByRole("button", { name: /Notifications/, expanded: true })
    .waitFor({ state: "visible" });
  const notificationDialog = page.getByRole("dialog", { name: "Notifications" });
  await notificationDialog.waitFor({ state: "visible" });
  await page.waitForFunction(() =>
    document.querySelector(".content")?.inert && document.querySelector(".sidebar")?.inert
  );
  if (!(await page.locator(".content").evaluate(element => element.inert)) ||
      !(await page.locator(".sidebar").evaluate(element => element.inert))) {
    throw new Error("The modal notification panel did not make background content inert.");
  }
  if (!(await notificationDialog.getByRole("button", { name: "Mark all as read" })
    .evaluate(element => element === document.activeElement))) {
    throw new Error("Notification flyout did not focus its first useful action.");
  }
  await assertVisible(page, "Event invitation");
  await assertVisible(page, "Wishlist activity");
  await screenshot(page, "notifications.png");
  await page.setViewportSize({ width: 390, height: 844 });
  await page.waitForTimeout(300);
  await assertMinimumTouchTarget(
    notificationDialog.locator(".notification-mark-read").first(),
    "Notification mark as read button"
  );
  await assertNoHorizontalScroll(page, "Notification panel on a phone");
  await page.screenshot({ path: path.join(walkthroughDirectory, "notifications-mobile.png") });
  await page.setViewportSize({ width: 1440, height: 1000 });
  await page.waitForTimeout(300);
  const unreadItems = page.locator(".notification-item.unread");
  const unreadBeforeHover = await unreadItems.count();
  if (unreadBeforeHover < 2) {
    throw new Error("The seeded notifications should start unread.");
  }
  await unreadItems.first().hover();
  await page.waitForTimeout(500);
  if (await unreadItems.count() !== unreadBeforeHover) {
    throw new Error("Hovering over a notification marked it as read.");
  }
  const notificationTime = page.locator(".notification-item time").first();
  const notificationTimeText = (await notificationTime.textContent())?.trim() ?? "";
  if (!/^(Just now|\d+ min ago|1 hour ago|\d+ hours ago)$/.test(notificationTimeText) ||
      !(await notificationTime.getAttribute("title"))?.endsWith("UTC")) {
    throw new Error(`Notification time was '${notificationTimeText}' instead of relative words with an exact title.`);
  }
  const markOneRead = unreadItems.first().getByRole("button", { name: /as read$/ });
  await markOneRead.click();
  await page.waitForFunction(
    expectedCount => document.querySelectorAll(".notification-item.unread").length === expectedCount,
    unreadBeforeHover - 1
  );
  const partlyReadResponse = await context.request.get(`${baseUrl}/api/notifications?includeRead=true`);
  const partlyRead = await partlyReadResponse.json();
  if (partlyRead.filter(notification => !notification.isRead).length !== unreadBeforeHover - 1) {
    throw new Error("Marking one notification as read did not persist exactly one change.");
  }
  await notificationDialog.getByRole("button", { name: "Mark all as read" }).click();
  await page.getByRole("status").filter({ hasText: "All notifications marked as read." })
    .waitFor({ state: "attached" });
  const closeNotifications = page.getByRole("button", { name: "Close notifications" });
  await page.waitForFunction(() =>
    document.activeElement?.id === "notification-close-button"
  );
  const notificationCountBeforeDelete = await page.locator(".notification-item").count();
  const notificationToDelete = page.locator(".notification-item").first();
  const deleteNotification = notificationToDelete.getByRole("button", { name: "Delete notification" });
  await deleteNotification.click();
  const deleteDialog = page.getByRole("dialog", { name: "Delete notification" });
  await deleteDialog.waitFor({ state: "visible" });
  await page.waitForFunction(() => {
    const panel = document.getElementById("notification-flyout");
    return panel !== null && panel.closest("[inert]") !== null;
  });
  if (!(await notificationDialog.evaluate(element => element.closest("[inert]") !== null))) {
    throw new Error("The notification panel remained interactive behind its delete dialog.");
  }
  await assertVisible(page, "This cannot be undone.");
  if (!(await deleteDialog.getByRole("button", { name: "Keep notification" })
    .evaluate(element => element === document.activeElement))) {
    throw new Error("Notification deletion did not focus its safe action.");
  }
  await screenshot(page, "notification-delete-dialog.png", false);
  await page.keyboard.press("Escape");
  await deleteDialog.waitFor({ state: "detached" });
  if (!(await deleteNotification.evaluate(element => element === document.activeElement))) {
    throw new Error("Closing notification deletion did not restore focus.");
  }
  await deleteNotification.click();
  await page.getByRole("button", { name: "Delete", exact: true }).click();
  await page.waitForFunction(
    expectedCount => document.querySelectorAll(".notification-item").length === expectedCount,
    notificationCountBeforeDelete - 1
  );
  if (!(await closeNotifications.evaluate(element => element === document.activeElement))) {
    throw new Error("Successful notification deletion did not keep focus in the open panel.");
  }
  const notificationsAfterDeleteResponse = await context.request.get(
    `${baseUrl}/api/notifications?includeRead=true`
  );
  const notificationsAfterDelete = await notificationsAfterDeleteResponse.json();
  if (notificationsAfterDelete.length !== notifications.length - 1 ||
      notificationsAfterDelete.some(notification => notification.publicId === notificationPublicId)) {
    throw new Error("Deleted notification remained available from the API.");
  }
  const repeatedNotificationDelete = await context.request.delete(
    `${baseUrl}/api/notifications/${notificationPublicId}`
  );
  if (repeatedNotificationDelete.status() !== 404) {
    throw new Error(`Repeated notification deletion returned ${repeatedNotificationDelete.status()}, expected 404.`);
  }
  await page.keyboard.press("Escape");
  await notificationDialog.waitFor({ state: "detached" });
  if (await notificationBell.getAttribute("aria-expanded") !== "false" ||
      !(await notificationBell.evaluate(element => element === document.activeElement))) {
    throw new Error("Closing notifications did not collapse the disclosure and restore focus.");
  }
  if (await page.locator(".content").evaluate(element => element.inert) ||
      await page.locator(".sidebar").evaluate(element => element.inert)) {
    throw new Error("Closing notifications left background content inert.");
  }

  const settingsMenu = page.locator("[data-settings-pane]");
  if (!(await settingsMenu.evaluate(pane => pane.open))) await settingsMenu.locator("summary").click();
  const themeChoice = page.getByRole("radiogroup", { name: "Theme", exact: true });
  const systemTheme = themeChoice.getByRole("radio", { name: "System", exact: true });
  const darkTheme = themeChoice.getByRole("radio", { name: "Dark", exact: true });
  await systemTheme.waitFor({ state: "attached" });
  await page.waitForFunction(() => !document.querySelector("#theme-choice-system")?.disabled);
  if (!(await systemTheme.isChecked()) || await themeChoice.getByRole("radio").count() !== 3) {
    throw new Error("The theme control should offer Light, Dark, and System, starting on System.");
  }
  await page.locator('label[for="theme-choice-dark"]').click();
  await page.waitForFunction(() => localStorage.getItem("theme") === "dark" &&
    document.documentElement.dataset.theme === "dark");
  if (!(await darkTheme.isChecked())) throw new Error("Choosing Dark did not select the Dark segment.");
  await darkTheme.focus();
  await page.keyboard.press("ArrowRight");
  await page.waitForFunction(() => localStorage.getItem("theme") === "system");
  await page.emulateMedia({ colorScheme: "dark" });
  await page.waitForFunction(() => document.documentElement.dataset.theme === "dark");
  await page.emulateMedia({ colorScheme: "light" });
  await page.waitForFunction(() => document.documentElement.dataset.theme === "light");
  await screenshot(page, "theme-choice-system.png", false);
  await page.locator('label[for="theme-choice-dark"]').click();
  await page.waitForFunction(() => localStorage.getItem("theme") === "dark");
  await screenshot(page, "theme-choice-dark.png", false);
  const selectedTheme = await page.evaluate(() => localStorage.getItem("theme"));
  if (selectedTheme !== "dark") {
    throw new Error(`Theme control stored '${selectedTheme}' instead of 'dark'.`);
  }
  await page.reload({ waitUntil: "domcontentloaded" });
  const persistedTheme = await page.evaluate(() => document.documentElement.dataset.theme);
  if (persistedTheme !== "dark") {
    throw new Error(`Theme did not persist after reload; found '${persistedTheme}'.`);
  }

  await visit(page, `/events/${manifest.eventPublicId}`, "Your gift exchange match", visitedRoutes);
  await assertTextContrast(page.locator(".gift-match-name"), "Dark gift recipient name");
  await screenshot(page, "event-details-dark.png");
  await page.getByRole("link", { name: "Manage draw", exact: true }).click();
  await assertVisible(page, "Assignments are ready");

  await visit(page, "/wishlists", "Keep your ideas handy and browse lists friends shared.", visitedRoutes);
  const darkWishlistLink = page.locator(".wishlist-card-link", { hasText: "Family Gift Ideas" });
  await darkWishlistLink.waitFor({ state: "visible" });
  await assertTextContrast(darkWishlistLink, "Dark wishlist card navigation link");
  await verifyWishlistCardNavigation(page, manifest, visitedRoutes, "wishlist-cards-dark");

  await visit(page, `/wishlists/${manifest.wishlistPublicId}/manage?section=sharing`, "Manage wishlist", visitedRoutes);
  await page.locator('.friends-access-card[aria-busy="false"]').waitFor({ state: "visible" });
  await verifySpecificFriendManagement(
    page,
    manifest,
    "wishlist-management-dark.png"
  );

  await visit(page, "/whats-new", "What's new", visitedRoutes);
  const whatsNewLink = page.locator("#primary-navigation").getByRole("link", { name: "What's new", exact: true });
  if (await whatsNewLink.evaluate(link => getComputedStyle(link).boxShadow === "none")) {
    throw new Error("The current footer destination did not show an active navigation indicator.");
  }
  if (!releaseVersion) {
    throw new Error("OPENWISH_RELEASE_VERSION must be set for release verification.");
  }
  const releasesResponse = await context.request.get(`${baseUrl}/releases.json`);
  if (!releasesResponse.ok()) {
    throw new Error(`Release metadata returned ${releasesResponse.status()}.`);
  }
  const [latestRelease] = await releasesResponse.json();
  if (latestRelease?.version !== releaseVersion || !latestRelease.title) {
    throw new Error("Latest release metadata does not match the build version.");
  }
  await assertVisible(page, `Version ${releaseVersion}`);
  await page.getByRole("link", { name: "OpenWish on GitHub (opens in a new tab)", exact: true }).waitFor();
  await assertVisible(page, latestRelease.title);
  await screenshot(page, "whats-new.png");

  await visit(page, "/Account/Manage", "Profile", visitedRoutes);
  const username = await page.locator("#username").inputValue();
  if (username !== "AlexDemo") {
    throw new Error(`Profile displayed unexpected username '${username}'.`);
  }
  if (await page.locator("#username").getAttribute("readonly") === null) {
    throw new Error("Profile username was not exposed as a readable, immutable value.");
  }
  await assertVisible(page, "Your phone number is not shown on wishlists or events.");
  await page.getByRole("navigation", { name: "Account settings" }).getByRole("link", { name: "Email" }).click();
  await page.getByRole("heading", { name: "Email", exact: true }).waitFor();
  await assertVisible(page, "Confirmed");
  await assertVisible(page, "We will send a confirmation link before changing your sign-in address.");
  await page.getByRole("link", { name: "Password", exact: true }).click();
  const passwordGuidance = page.locator("#password-guidance");
  await passwordGuidance.waitFor({ state: "visible" });
  if (!(await passwordGuidance.textContent()).includes("6 to 100 characters")) {
    throw new Error("Password settings did not expose the enforced length limits.");
  }
  await page.getByRole("link", { name: "Personal data", exact: true }).click();
  await assertVisible(page, "Download personal data");
  await assertVisible(page, "Review account deletion");
  await screenshot(page, "account-settings.png");
  await page.getByRole("link", { name: "Review account deletion" }).click();
  await assertVisible(page, "This permanently removes your account and personal data.");
  await assertVisible(page, "Keep my account");
  await assertVisible(page, "Delete my account");
  const keepAccount = page.getByRole("link", { name: "Keep my account" });
  const deleteAccount = page.getByRole("button", { name: "Delete my account" });
  if (!(await keepAccount.evaluate((safeAction, destructiveAction) =>
    safeAction.compareDocumentPosition(destructiveAction) & Node.DOCUMENT_POSITION_FOLLOWING,
  await deleteAccount.elementHandle()))) {
    throw new Error("Account deletion did not keep the safe action before the destructive action.");
  }
  await page.getByRole("link", { name: "Keep my account" }).click();
  await page.getByRole("heading", { name: "Personal data", exact: true }).waitFor();

  await visit(page, "/Account/Manage/TwoFactorAuthentication", "Two-factor authentication is off.", visitedRoutes);
  const setupAuthenticatorLink = page.getByRole("link", { name: "Set up authenticator app" });
  if (await setupAuthenticatorLink.getAttribute("href") !== "Account/Manage/EnableAuthenticator") {
    throw new Error("Authenticator setup did not expose the expected route.");
  }
  await visit(page, "/Account/Manage/EnableAuthenticator", "Set up authenticator app", visitedRoutes);
  const authenticatorKey = (await page.locator("#shared-key").textContent())?.replace(/\s/g, "");
  if (!authenticatorKey) {
    throw new Error("Authenticator setup did not provide a manual key.");
  }
  await page.getByLabel("Verification code").fill("abc123");
  await page.getByRole("button", { name: "Verify and enable 2FA" }).click();
  await assertVisible(page, "The verification code must contain exactly 6 digits.");
  await enableTwoFactorAuthentication(page, authenticatorKey);
  await assertVisible(page, "They will not be shown again.");
  if (await page.getByRole("list", { name: "Recovery codes" }).getByRole("listitem").count() !== 10) {
    throw new Error("Authenticator setup did not provide ten recovery codes.");
  }
  const doneSavingCodes = page.getByRole("link", { name: "Done saving codes" });
  if (await doneSavingCodes.getAttribute("href") !== "Account/Manage/TwoFactorAuthentication") {
    throw new Error("Recovery-code display did not provide the expected completion destination.");
  }
  await visit(page, "/Account/Manage/TwoFactorAuthentication", "Two-factor authentication is on.", visitedRoutes);
  await screenshot(page, "two-factor-settings.png");

  await page.getByRole("link", { name: "Replace recovery codes" }).click();
  await assertVisible(page, "Your current recovery codes will stop working immediately.");
  await assertVisible(page, "Keep current recovery codes");
  await assertVisible(page, "Replace recovery codes");
  const keepRecoveryCodes = page.getByRole("link", { name: "Keep current recovery codes" });
  if (await keepRecoveryCodes.getAttribute("href") !== "Account/Manage/TwoFactorAuthentication") {
    throw new Error("Recovery-code replacement did not provide the expected safe destination.");
  }
  await visit(page, "/Account/Manage/TwoFactorAuthentication", "Two-factor authentication is on.", visitedRoutes);

  await page.getByRole("link", { name: "Reset authenticator app" }).click();
  await assertVisible(page, "Your current authenticator codes will stop working immediately.");
  await assertVisible(page, "Keep current authenticator");
  const keepAuthenticator = page.getByRole("link", { name: "Keep current authenticator" });
  if (await keepAuthenticator.getAttribute("href") !== "Account/Manage/TwoFactorAuthentication") {
    throw new Error("Authenticator reset did not provide the expected safe destination.");
  }
  await visit(page, "/Account/Manage/TwoFactorAuthentication", "Two-factor authentication is on.", visitedRoutes);

  await page.getByRole("link", { name: "Turn off 2FA" }).click();
  await assertVisible(page, "Your account will rely on your password alone when you sign in.");
  await assertVisible(page, "Keep 2FA on");
  await screenshot(page, "two-factor-disable.png");
  await Promise.all([
    page.waitForURL("**/Account/Manage/TwoFactorAuthentication"),
    page.getByRole("button", { name: "Turn off 2FA" }).click()
  ]);
  await assertVisible(page, "Two-factor authentication is off.");

  await visit(page, "/events", "Neighborhood Gift Exchange", visitedRoutes);
  await verifyEventCardNavigation(page, createdEventPublicId, visitedRoutes);
  const lifecycleListResponse = await context.request.post(`${baseUrl}/api/events/${createdEventPublicId}/wishlists`, {
    data: { name: "Holiday keepsakes", isFriendsOnly: true }
  });
  if (!lifecycleListResponse.ok()) throw new Error(await lifecycleListResponse.text());
  const lifecycleList = await lifecycleListResponse.json();
  const lifecycleIdeaResponse = await context.request.post(`${baseUrl}/api/wishlists/${lifecycleList.publicId}/items`, {
    data: { name: "Handmade ornament" }
  });
  if (!lifecycleIdeaResponse.ok()) throw new Error(await lifecycleIdeaResponse.text());
  const createdEventCard = page.locator(".event-card").filter({ hasText: "Neighborhood Gift Exchange" });
  const createdEventActions = createdEventCard.getByRole("button", { name: "Actions for Neighborhood Gift Exchange" });
  await createdEventActions.click();
  await createdEventCard.getByRole("button", { name: "Delete" }).click();
  const eventDeleteDialog = page.getByRole("dialog", { name: "Delete event" });
  await eventDeleteDialog.waitFor({ state: "visible" });
  await eventDeleteDialog.getByText("Handmade ornament", { exact: true }).waitFor();
  const cancelEventDeletion = eventDeleteDialog.getByRole("button", { name: "Cancel" });
  if (!(await cancelEventDeletion.evaluate(element => element === document.activeElement))) {
    throw new Error("The shared dialog did not focus its safe action.");
  }
  if (!(await createdEventActions.evaluate(element => element.closest("[inert]") !== null))) {
    throw new Error("The shared dialog did not make background content inert.");
  }
  await eventDeleteDialog.getByRole("button", { name: "Continue" }).click();
  await eventDeleteDialog.getByRole("button", { name: "Delete event" }).waitFor({ state: "visible" });
  await screenshot(page, "event-delete-dialog.png", false);
  await page.keyboard.press("Escape");
  await eventDeleteDialog.waitFor({ state: "detached" });
  if (!(await createdEventActions.evaluate(element => element === document.activeElement))) {
    throw new Error("The shared dialog did not restore focus to its opener.");
  }
  await createdEventActions.click();
  await createdEventCard.getByRole("button", { name: "Delete" }).click();
  await page.getByRole("button", { name: "Continue" }).click();
  await page.getByRole("button", { name: "Delete event" }).click();
  await createdEventCard.waitFor({ state: "detached" });
  await page.waitForFunction(() => document.activeElement?.matches("main h1, main h2, main h3, main"));
  await visit(page, "/wishlists", "Holiday keepsakes", visitedRoutes);
  const keepsakesActions = page.getByRole("button", { name: "Actions for Holiday keepsakes" });
  await keepsakesActions.click();
  await page.getByRole("button", { name: "Archive wishlist" }).click();
  const archiveDialog = page.getByRole("dialog", { name: "Archive wishlist" });
  await archiveDialog.getByText(/Only you will be able to see it/).waitFor();
  await archiveDialog.getByRole("button", { name: "Archive wishlist" }).click();
  await keepsakesActions.waitFor({ state: "detached" });
  await page.getByRole("link", { name: "Archive", exact: true }).click();
  await page.getByRole("heading", { name: "Archived wishlists" }).waitFor();
  await keepsakesActions.waitFor();
  await screenshot(page, "wishlist-archive.png");
  await page.setViewportSize({ width: 390, height: 844 });
  await screenshot(page, "wishlist-archive-mobile.png");
  await keepsakesActions.click();
  await page.getByRole("button", { name: "Restore wishlist" }).click();
  await page.getByRole("dialog", { name: "Restore wishlist" }).getByRole("button", { name: "Restore wishlist" }).click();
  await page.getByRole("heading", { name: "No archived wishlists" }).waitFor();
  await page.getByRole("link", { name: "Back to wishlists" }).click();
  await keepsakesActions.click();
  await page.locator(".wishlist-card").filter({ hasText: "Holiday keepsakes" }).getByRole("button", { name: "Delete", exact: true }).click();
  const deleteWishlistDialog = page.getByRole("dialog", { name: "Delete wishlist" });
  await deleteWishlistDialog.getByText("Handmade ornament", { exact: true }).waitFor();
  await screenshot(page, "wishlist-delete-preview-mobile.png");
  await page.setViewportSize({ width: 1280, height: 900 });
  await screenshot(page, "wishlist-delete-preview.png");
  await deleteWishlistDialog.getByRole("button", { name: "Delete wishlist" }).click();
  await keepsakesActions.waitFor({ state: "detached" });

  if (diagnostics.browserErrors.length > 0) {
    throw new Error(`Owner browser errors: ${diagnostics.browserErrors.join(" | ")}`);
  }
  if (diagnostics.failedResponses.length > 0) {
    throw new Error(`Owner failed responses: ${diagnostics.failedResponses.join(" | ")}`);
  }

  results.push({
    scenario: "owner-desktop",
    loginStatus,
    visitedRoutes,
    assertions: [
      "dashboard data",
      "owned and friend wishlists",
      "authenticated owned and friend wishlist API data",
      "whole-card wishlist navigation and independent overflow actions on desktop, tablet, mobile, and dark theme",
      "wishlist keyboard navigation, named deletion confirmation, and cancel focus restoration",
      "wishlist overflow hover feedback on desktop, tablet, mobile, and dark theme",
      "whole-card event navigation, keyboard focus, independent overflow actions, and mobile touch targets",
      "organizer setup shortcuts preserve the event route and scroll to invitations, wishlists, and draw",
      "wishlist tab navigation preserves scroll and Tab enters the selected panel",
      "wishlist items and pricing",
      "accessible product links",
      "focus-safe duplicate-resistant wishlist item deletion",
      "PostgreSQL concurrent item deletion and one-winner activity logging",
      "personal activity keeps removal but hides earlier history for removed items",
      "gift match next step, privacy, and responsive layout",
      "friends and pending requests",
      "accessible notification updates and deletion",
      "immediate wishlist discovery",
      "filtered wishlist recovery, collapsed item filters, and tablet layout",
      "compact expanded filters and forms on desktop, tablet, and mobile with touch-sized controls",
      "keyboard disclosure preserves filter choices and event details",
      "friend invitation validation",
      "accessible loading updates",
      "wishlist management labels and contrast",
      "contextual wishlist and item creation navigation",
      "standalone product-link validation and retry",
      "inclusive event creation context",
      "state-aware theme persistence",
      "current release history",
      "account settings requirements and deletion safety",
      "two-factor status, setup, recovery, reset, and disable safety",
      "wishlist archive and restore, and gift previews before wishlist and event deletion"
    ]
  });
  await context.close();
  return { notificationPublicId };
}

const capturedProductImage = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 120">
<rect width="120" height="120" rx="18" fill="#f4efe4"/>
<rect x="46" y="16" width="28" height="10" rx="4" fill="#2f4858"/>
<path d="M40 30h40l7 58H33z" fill="#e3a72f"/>
<circle cx="60" cy="58" r="13" fill="#fff6d8"/>
<rect x="31" y="88" width="58" height="13" rx="5" fill="#2f4858"/>
</svg>`;

const capturedProductPage = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>Trail Lantern | Shop Example</title>
<meta property="og:title" content="Trail Lantern">
<meta property="og:description" content="Rechargeable camping lantern with a warm dimmer.">
<meta property="og:image" content="https://shop.example/images/trail-lantern.svg">
<script type="application/ld+json">
{"@context":"https://schema.org","@type":"Product","name":"Trail Lantern",
"description":"Rechargeable camping lantern with a warm dimmer.",
"image":"https://shop.example/images/trail-lantern.svg",
"offers":{"@type":"Offer","price":"34.99","priceCurrency":"USD"}}
</script>
</head>
<body><h1>Trail Lantern</h1><p>$34.99</p></body>
</html>`;

// Stores with very long metadata must not push the capture address past common request-line limits.
const unavailableCaptureImagePath = "/images/glow-lamp-unavailable.png";

const longMetadataProductPage = `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<title>Trail Lantern Deluxe | Shop Example</title>
<meta property="og:title" content="Trail Lantern Deluxe ${"– Édition spéciale lumière chaude ".repeat(120)}">
<meta property="og:description" content="${"Lanterne rechargeable très lumineuse, idéale pour le camping. ".repeat(60)}">
<meta property="og:image" content="https://shop.example/images/${"trail-lantern-".repeat(140)}.svg">
<meta property="product:price:amount" content="54.99">
</head>
<body><h1>Trail Lantern Deluxe</h1></body>
</html>`;

async function pasteText(locator, text) {
  await locator.evaluate((element, value) => {
    const clipboardData = new DataTransfer();
    clipboardData.setData("text/plain", value);
    element.dispatchEvent(new ClipboardEvent("paste", { clipboardData, bubbles: true, cancelable: true }));
  }, text);
}

async function verifyProductCaptureJourney(browser, results) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  await context.route("https://shop.example/**", route => {
    const requestUrl = new URL(route.request().url());
    if (requestUrl.pathname === unavailableCaptureImagePath) {
      return route.fulfill({ status: 200, contentType: "image/png", body: "not an image" });
    }
    return requestUrl.pathname.endsWith(".svg")
      ? route.fulfill({ status: 200, contentType: "image/svg+xml", body: capturedProductImage })
      : route.fulfill({
        status: 200,
        contentType: "text/html; charset=utf-8",
        body: requestUrl.pathname === "/products/trail-lantern-deluxe" ? longMetadataProductPage : capturedProductPage
      });
  });
  const page = await context.newPage();
  const diagnostics = monitorPage(page);
  const visitedRoutes = [];
  const loginStatus = await login(context, "owner", ownerEmail);

  const manifestResponse = await context.request.get(`${baseUrl}/manifest.webmanifest`);
  if (!manifestResponse.ok() ||
      !(manifestResponse.headers()["content-type"] ?? "").includes("application/manifest+json")) {
    throw new Error("The web app manifest was not served with its manifest content type.");
  }
  const appManifest = await manifestResponse.json();
  const shareTargetAction = appManifest.share_target?.action
    ? new URL(appManifest.share_target.action, `${baseUrl}/manifest.webmanifest`).pathname
    : null;
  if (shareTargetAction !== "/add" ||
      appManifest.share_target?.method !== "GET" ||
      appManifest.share_target?.params?.url !== "url" ||
      appManifest.share_target?.params?.text !== "text" ||
      appManifest.share_target?.params?.title !== "title" ||
      !appManifest.icons?.some(icon => icon.sizes === "512x512")) {
    throw new Error("The installed app cannot receive shared product links.");
  }

  const dashboardActivity = await recordDashboardWelcomeStates(page);
  await visit(page, "/", "Quick add an idea", visitedRoutes);
  await assertDashboardWelcomeSurvivesHydration(page, dashboardActivity);
  if (await page.locator('link[rel="manifest"]').getAttribute("href") !== "manifest.webmanifest") {
    throw new Error("Pages do not link the web app manifest.");
  }
  const dashboardQuickAdd = page.getByLabel("Quick add an idea");
  if (await dashboardQuickAdd.getAttribute("aria-describedby") !== "dashboard-quick-add-help") {
    throw new Error("The dashboard quick add field is not connected to its help text.");
  }
  await dashboardQuickAdd.fill("Cozy wool socks");
  await dashboardQuickAdd.press("Enter");
  await page.waitForURL(url => url.pathname === "/add" && url.searchParams.get("text") === "Cozy wool socks");
  await page.getByRole("heading", { name: "Cozy wool socks" }).waitFor({ state: "visible" });
  const chooseWishlist = page.getByRole("region", { name: "Choose a wishlist" });
  await chooseWishlist.getByRole("link", { name: /Family Gift Ideas/ }).waitFor({ state: "visible" });
  if (await chooseWishlist.getAttribute("aria-busy") !== "false") {
    throw new Error("The wishlist choices did not finish loading.");
  }

  await visit(page, "/add", "Add to a wishlist", visitedRoutes);
  await assertVisible(page, "Add ideas from anywhere");
  const quickAddText = page.getByLabel("Link or gift idea");
  if (await quickAddText.getAttribute("aria-describedby") !== "quick-add-help") {
    throw new Error("The quick add field is not connected to its help text.");
  }
  const emptyQuickAdd = page.getByRole("alert")
    .filter({ hasText: "Paste a product link or type an idea to continue." });
  for (let attempt = 0; ; attempt++) {
    await page.getByRole("button", { name: "Continue" }).click();
    try {
      await emptyQuickAdd.waitFor({ state: "visible", timeout: 2000 });
      break;
    } catch (error) {
      if (attempt >= 5) {
        throw new Error("Continuing without a link or idea did not explain what to enter.");
      }
    }
  }
  const bookmarkletButton = page.getByRole("link", { name: "Add to OpenWish" });
  const bookmarklet = await bookmarkletButton.getAttribute("href");
  if (!bookmarklet?.startsWith("javascript:(()=>{") ||
      !bookmarklet.includes(`'${baseUrl}/'+'add?'`) ||
      /[%#\r\n]/.test(bookmarklet)) {
    throw new Error("The bookmarklet does not send products to this OpenWish site.");
  }
  await bookmarkletButton.click();
  await page.getByRole("status")
    .filter({ hasText: "Drag the Add to OpenWish button to your bookmarks bar" })
    .waitFor({ state: "visible" });
  await assertMinimumTouchTarget(bookmarkletButton, "Bookmarklet button");
  await screenshot(page, "quick-add.png");

  const storePage = await context.newPage();
  await storePage.goto("https://shop.example/products/trail-lantern?utm_source=newsletter&ref=share");
  const [capturePage] = await Promise.all([
    storePage.waitForEvent("popup"),
    storePage.evaluate(script => (0, eval)(script), bookmarklet.slice("javascript:".length))
  ]);
  const captureDiagnostics = monitorPage(capturePage);
  await capturePage.waitForURL(url => url.origin === baseUrl && url.pathname === "/add");
  const capturedQuery = new URL(capturePage.url()).searchParams;
  if (capturedQuery.get("title") !== "Trail Lantern" ||
      capturedQuery.get("price") !== "34.99" ||
      capturedQuery.get("currency") !== "USD" ||
      capturedQuery.get("image") !== "https://shop.example/images/trail-lantern.svg" ||
      !capturedQuery.get("url")?.startsWith("https://shop.example/products/trail-lantern")) {
    throw new Error(`The bookmarklet did not capture the product details: ${capturePage.url()}`);
  }
  await storePage.goto("https://shop.example/products/trail-lantern-deluxe");
  const [longMetadataCapturePage] = await Promise.all([
    storePage.waitForEvent("popup"),
    storePage.evaluate(script => (0, eval)(script), bookmarklet.slice("javascript:".length))
  ]);
  const longMetadataDiagnostics = monitorPage(longMetadataCapturePage);
  await longMetadataCapturePage.waitForURL(url => url.origin === baseUrl && url.pathname === "/add");
  const longMetadataCaptureUrl = new URL(longMetadataCapturePage.url());
  if (longMetadataCaptureUrl.search.length > 6001 ||
      longMetadataCaptureUrl.searchParams.get("url") !== "https://shop.example/products/trail-lantern-deluxe" ||
      !longMetadataCaptureUrl.searchParams.get("title")?.startsWith("Trail Lantern Deluxe") ||
      longMetadataCaptureUrl.searchParams.get("price") !== "54.99") {
    throw new Error(`The bookmarklet did not keep a long product page within request limits: ${longMetadataCaptureUrl.search.length} characters.`);
  }
  await longMetadataCapturePage.getByRole("heading", { name: /^Trail Lantern Deluxe/ }).waitFor({ state: "visible" });
  await longMetadataCapturePage.close();
  await storePage.close();
  await capturePage.getByRole("heading", { name: "Trail Lantern" }).waitFor({ state: "visible" });
  await capturePage.getByText("34.99").first().waitFor({ state: "visible" });
  await capturePage.getByText("shop.example").first().waitFor({ state: "visible" });
  const captureChoices = capturePage.getByRole("region", { name: "Choose a wishlist" });
  const emojiWishlistChoice = captureChoices.getByRole("link", { name: /Emoji Test Wishlist/ });
  await emojiWishlistChoice.waitFor({ state: "visible" });
  await captureChoices.getByRole("link", { name: /Family Gift Ideas/ }).waitFor({ state: "visible" });
  const choiceHref = await emojiWishlistChoice.getAttribute("href");
  if (!/^\/wishlists\/[^/]+\/items\/new\?url=https%3A%2F%2Fshop\.example%2Fproducts%2Ftrail-lantern&title=Trail%20Lantern/.test(choiceHref ?? "")) {
    throw new Error(`The wishlist choice does not carry the captured product: ${choiceHref}`);
  }
  await screenshot(capturePage, "quick-add-capture.png");

  await emojiWishlistChoice.click();
  await capturePage.waitForURL(url => /^\/wishlists\/[^/]+\/items\/new$/.test(url.pathname));
  const captureWishlistPath = new URL(capturePage.url()).pathname.replace(/\/items\/new$/, "");
  await assertVisible(capturePage, "Add an item");
  await capturePage.getByRole("status")
    .filter({ hasText: "The product link is ready. Review the details before saving." })
    .waitFor({ state: "visible", timeout: 30000 });
  const capturedFields = {
    name: await capturePage.getByLabel("Name").inputValue(),
    description: await capturePage.getByLabel("Description").inputValue(),
    price: await capturePage.getByLabel("Estimated price").inputValue(),
    currency: await capturePage.getByLabel("Price currency").inputValue(),
    url: await capturePage.getByLabel("Product Link").inputValue(),
    importUrl: await capturePage.getByLabel("Product URL").inputValue(),
    whereToBuy: await capturePage.getByLabel("Where to buy").inputValue()
  };
  if (capturedFields.name !== "Trail Lantern" ||
      capturedFields.description !== "Rechargeable camping lantern with a warm dimmer." ||
      Number(capturedFields.price) !== 34.99 ||
      capturedFields.currency !== "USD" ||
      capturedFields.url !== "https://shop.example/products/trail-lantern" ||
      capturedFields.importUrl !== "https://shop.example/products/trail-lantern" ||
      capturedFields.whereToBuy !== "shop.example") {
    throw new Error(`The captured product did not prefill the item: ${JSON.stringify(capturedFields)}`);
  }
  await capturePage.getByRole("button", { name: "Remove image" }).waitFor({ state: "visible" });
  await screenshot(capturePage, "add-item-from-capture.png");
  await capturePage.getByLabel("Price currency").selectOption("EUR");
  await chooseAddAction(capturePage, "Add item");
  await capturePage.waitForURL(url => url.pathname === captureWishlistPath);
  const savedCaptureLink = capturePage.getByRole("link", {
    name: "View Trail Lantern product (opens in a new tab)"
  });
  await savedCaptureLink.waitFor({ state: "visible" });
  await capturePage.getByText("34.99 EUR", { exact: true }).waitFor({ state: "visible" });
  if (await savedCaptureLink.getAttribute("href") !== "https://shop.example/products/trail-lantern") {
    throw new Error("The captured product link was not saved.");
  }

  const pasteHint = capturePage.getByText("Have a product link? Paste it anywhere on this page to add it.", { exact: true });
  if (await pasteHint.count() === 0) {
    throw new Error("The wishlist did not render paste guidance for editors.");
  }
  const hasHoverPointer = await capturePage.evaluate(() => matchMedia("(hover: hover)").matches);
  if (hasHoverPointer) {
    await pasteHint.filter({ visible: true }).first().waitFor({ state: "visible" });
  } else {
    await pasteHint.first().waitFor({ state: "hidden" });
  }
  const pastedItemDialog = capturePage.getByRole("dialog", { name: "Add item" });
  for (let attempt = 0; ; attempt++) {
    await pasteText(
      capturePage.locator("body"),
      "Handmade Ceramic Tea Mug https://gifts.example/products/handmade-ceramic-tea-mug?utm_source=newsletter"
    );
    try {
      await pastedItemDialog.waitFor({ state: "visible", timeout: 3000 });
      break;
    } catch (error) {
      if (attempt >= 4) {
        throw new Error("Pasting a product link on the wishlist did not start a new item.");
      }
    }
  }
  await pastedItemDialog.getByRole("status")
    .filter({ hasText: "gifts.example didn't share product details" })
    .waitFor({ state: "visible", timeout: 30000 });
  const pastedFields = {
    name: await pastedItemDialog.getByLabel("Name").inputValue(),
    importUrl: await pastedItemDialog.getByLabel("Product URL").inputValue(),
    url: await pastedItemDialog.getByLabel("Product Link").inputValue(),
    whereToBuy: await pastedItemDialog.getByLabel("Where to buy").inputValue()
  };
  if (pastedFields.name !== "Handmade Ceramic Tea Mug" ||
      pastedFields.importUrl !== "https://gifts.example/products/handmade-ceramic-tea-mug" ||
      pastedFields.url !== "https://gifts.example/products/handmade-ceramic-tea-mug" ||
      pastedFields.whereToBuy !== "gifts.example") {
    throw new Error(`Pasting shared text did not fill the new item: ${JSON.stringify(pastedFields)}`);
  }
  await screenshot(capturePage, "wishlist-paste-import.png", false);
  await chooseAddAction(pastedItemDialog, "Add item");
  await pastedItemDialog.waitFor({ state: "detached" });
  await capturePage.getByRole("alert")
    .filter({ hasText: "Handmade Ceramic Tea Mug added to the wishlist." })
    .waitFor({ state: "visible" });

  const addItemButton = capturePage.getByRole("button", { name: "Add item", exact: true }).first();
  await addItemButton.click();
  const sharedTextDialog = capturePage.getByRole("dialog", { name: "Add item" });
  await sharedTextDialog.waitFor({ state: "visible" });
  const sharedTextField = sharedTextDialog.getByLabel("Product URL");
  await pasteText(
    sharedTextField,
    "Cozy Sherpa Throw by Fireside Goods https://home.example/products/cozy-sherpa-throw?utm_campaign=share"
  );
  await sharedTextDialog.getByRole("status")
    .filter({ hasText: "home.example didn't share product details" })
    .waitFor({ state: "visible", timeout: 30000 });
  if (await sharedTextField.inputValue() !== "https://home.example/products/cozy-sherpa-throw" ||
      await sharedTextDialog.getByLabel("Name").inputValue() !== "Cozy Sherpa Throw by Fireside Goods") {
    throw new Error("Pasting shared text into the product URL field did not import the product.");
  }
  await sharedTextDialog.getByRole("button", { name: "Cancel" }).click();
  await sharedTextDialog.waitFor({ state: "detached" });

  const unavailableImageUrl = `https://shop.example${unavailableCaptureImagePath}`;
  await capturePage.goto(`${baseUrl}${captureWishlistPath}/items/new?${new URLSearchParams({
    url: "https://shop.example/products/glow-lamp",
    title: "Glow Lamp",
    image: unavailableImageUrl
  })}`);
  await capturePage.getByRole("status")
    .filter({ hasText: "The product link is ready. Review the details before saving." })
    .waitFor({ state: "visible", timeout: 30000 });
  await capturePage.locator(`img[src="${unavailableImageUrl}"]`).waitFor({ state: "detached" });
  if (await capturePage.getByLabel("Name").inputValue() !== "Glow Lamp" ||
      await capturePage.getByRole("button", { name: "Remove image" }).count() > 0) {
    throw new Error("A captured image that could not load still appeared on the new item.");
  }
  await chooseAddAction(capturePage, "Add item");
  await capturePage.waitForURL(url => url.pathname === captureWishlistPath);
  await capturePage.getByRole("link", { name: "View Glow Lamp product (opens in a new tab)" })
    .waitFor({ state: "visible" });
  if (await capturePage.locator(`img[src="${unavailableImageUrl}"]`).count() > 0) {
    throw new Error("A captured image that could not load was saved with the item.");
  }
  await capturePage.getByRole("button", { name: "Delete Glow Lamp" }).click();
  const unavailableImageDeleteDialog = capturePage.getByRole("dialog", { name: "Delete item" });
  await unavailableImageDeleteDialog.getByRole("button", { name: "Delete item" }).click();
  await unavailableImageDeleteDialog.waitFor({ state: "detached" });

  // The captured image is served only to this browser context, so remove the item before other journeys run.
  await capturePage.getByRole("button", { name: "Delete Trail Lantern" }).click();
  const captureDeleteDialog = capturePage.getByRole("dialog", { name: "Delete item" });
  await captureDeleteDialog.getByRole("button", { name: "Delete item" }).click();
  await captureDeleteDialog.waitFor({ state: "detached" });
  await savedCaptureLink.waitFor({ state: "detached" });

  await page.evaluate(() => localStorage.setItem("theme", "dark"));
  await visit(page, "/add?text=Trail%20lantern%20https%3A%2F%2Fshop.example%2Fproducts%2Ftrail-lantern", "Choose a wishlist", visitedRoutes);
  if (await page.evaluate(() => document.documentElement.dataset.theme) !== "dark") {
    throw new Error("The quick add page did not use the saved dark theme.");
  }
  await page.getByRole("heading", { name: "Trail lantern" }).waitFor({ state: "visible" });
  await page.getByRole("region", { name: "Choose a wishlist" })
    .getByRole("link", { name: /Family Gift Ideas/ })
    .waitFor({ state: "visible" });
  await assertTextContrast(page.locator(".wishlist-choice strong").first(), "Dark wishlist choice name");
  await screenshot(page, "quick-add-capture-dark.png");
  await visit(page, "/add", "Add ideas from anywhere", visitedRoutes);
  await screenshot(page, "quick-add-dark.png");
  await page.evaluate(() => localStorage.setItem("theme", "light"));

  for (const [label, pageDiagnostics] of [
    ["Quick add", diagnostics],
    ["Captured product", captureDiagnostics],
    ["Long product capture", longMetadataDiagnostics]
  ]) {
    if (pageDiagnostics.browserErrors.length > 0) {
      throw new Error(`${label} browser errors: ${pageDiagnostics.browserErrors.join(" | ")}`);
    }
    if (pageDiagnostics.failedResponses.length > 0) {
      throw new Error(`${label} failed responses: ${pageDiagnostics.failedResponses.join(" | ")}`);
    }
  }
  await context.close();

  const guestContext = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const guestPage = await guestContext.newPage();
  const guestDiagnostics = monitorPage(guestPage);
  await login(guestContext, "guest", guestEmail);
  await visit(guestPage, "/add?text=Board%20game", "Choose a wishlist", visitedRoutes);
  // The guest can view Family Gift Ideas but cannot add to it, so there is no list to choose.
  await guestPage.getByRole("heading", { name: "You don't have a wishlist yet" }).waitFor({ state: "visible" });
  await guestPage.getByRole("link", { name: "Create a wishlist" }).waitFor({ state: "visible" });
  if (await guestPage.getByRole("link", { name: /Family Gift Ideas/ }).count() !== 0) {
    throw new Error("Quick add offered a wishlist the person can only view.");
  }
  if (guestDiagnostics.browserErrors.length > 0 || guestDiagnostics.failedResponses.length > 0) {
    throw new Error(
      `Guest quick add errors: ${[...guestDiagnostics.browserErrors, ...guestDiagnostics.failedResponses].join(" | ")}`
    );
  }
  await guestContext.close();

  results.push({
    scenario: "product-capture",
    loginStatus,
    visitedRoutes,
    assertions: [
      "installable app manifest with a product share target",
      "dashboard quick add hands off to wishlist choice",
      "quick add empty-state guidance and bookmarklet setup",
      "bookmarklet captures name, description, price, and image from a store page",
      "bookmarklet keeps pages with very long metadata within request limits",
      "captured product prefills a new item and saves with its clean link",
      "a captured image that cannot load is not saved with the item",
      "pasting a product link anywhere on a wishlist starts a new item",
      "shared text pasted into the product field imports the link and name",
      "dark quick add contrast",
      "view-only shared wishlists are not offered for quick add"
    ]
  });
}

async function verifyAccountFreeGuests(browser, results) {
  const organizer = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const guest = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const mailUrl = process.env.OPENWISH_MAIL_URL;
  if (!mailUrl) throw new Error("Account-free verification requires an isolated mail capture service.");
  await login(organizer, "owner", ownerEmail);
  const api = async (method, route, data) => {
    const response = await organizer.request.fetch(`${baseUrl}/api/events${route}`, { method, data });
    if (!response.ok()) throw new Error(`Guest setup ${method}: ${response.status()} ${await response.text()}`);
    return response.status() === 204 ? null : response.json();
  };
  const email = `guest-no-account-${Date.now()}@example.test`;
  const latestMessage = async (recipientEmail = email) => {
    const response = await organizer.request.get(`${mailUrl}/api/v1/messages`);
    if (!response.ok()) throw new Error(`Mail capture returned ${response.status()}.`);
    const inbox = await response.json();
    const message = inbox.messages.find(message => message.To.some(to => to.Address === recipientEmail));
    if (!message) throw new Error("Guest access email was not delivered.");
    const detail = await organizer.request.get(`${mailUrl}/api/v1/message/${message.ID}`);
    return detail.json();
  };
  const latestLink = async (recipientEmail = email) => {
    const content = await latestMessage(recipientEmail);
    if (/your gift recipient/i.test(content.HTML)) throw new Error("The guest email spoiled the match.");
    const token = content.HTML.match(/#access=([A-F0-9]{64})/)?.[1];
    if (!token) throw new Error("The guest email had no private access link.");
    return `${baseUrl}/guest#access=${token}`;
  };
  const evt = await api("POST", "", {
    name: "Cabin gifts, no accounts needed", date: "2026-12-25T18:00:00Z",
    budget: 35, description: "Choose something cozy for a winter weekend.",
    isGiftExchange: true, allowGuestParticipants: true, useGiftBoxReveal: true, eventUsers: []
  });
  const invite = await api("POST", `/${evt.publicId}/invitations/email`, { email });
  const page = await guest.newPage();
  const diagnostics = monitorPage(page);
  const connect = async link => {
    // Email links open a fresh document; a same-path hash change would not reload /guest.
    await page.goto("about:blank");
    await page.goto(link);
    const button = page.getByRole("button", { name: "Continue with my private invitation" });
    await button.waitFor({ state: "visible" });
    if (new URL(page.url()).hash) throw new Error("The guest credential remained in browser history.");
    await button.click();
    await page.waitForURL(`${baseUrl}/guest`);
  };
  const invitationEmail = await latestMessage();
  const accountLink = invitationEmail.HTML.match(/href="([^"]*\/accept-invite\?[^"]*#access=[A-F0-9]{64})"/)?.[1]?.replaceAll("&amp;", "&");
  if (!accountLink || !/Continue without an account/.test(invitationEmail.HTML)) {
    throw new Error("The invitation email didn't offer both an account and a no-account choice.");
  }
  const emailPreview = await guest.newPage();
  await emailPreview.setContent(invitationEmail.HTML);
  await emailPreview.screenshot({ path: path.join(walkthroughDirectory, "invitation-email-desktop.png") });
  await emailPreview.setViewportSize({ width: 390, height: 844 });
  await assertNoHorizontalScroll(emailPreview, "invitation email");
  await emailPreview.screenshot({ path: path.join(walkthroughDirectory, "invitation-email-mobile.png") });
  await emailPreview.close();
  await page.goto(accountLink.replace(/^https?:\/\/[^/]+/, baseUrl));
  const joinChoice = page.getByTestId("continue-without-account");
  await joinChoice.waitFor({ state: "visible" });
  await screenshot(page, "invitation-join-choice.png");
  await page.getByRole("link", { name: "Create account", exact: true }).click();
  await page.waitForURL(/\/Account\/Register/);
  const registerChoice = page.getByTestId("register-without-account");
  await registerChoice.waitFor({ state: "visible" });
  await screenshot(page, "register-without-account.png");
  const loginHref = await page.locator(".auth-switch").getByRole("link", { name: "Sign in", exact: true }).getAttribute("href");
  if (!/#access=[A-F0-9]{64}$/.test(loginHref ?? "")) throw new Error("The Sign in link dropped the no-account choice.");
  await registerChoice.getByRole("link", { name: "Continue without an account" }).click();
  await page.getByRole("button", { name: "Continue with my private invitation" }).waitFor({ state: "visible" });
  if (new URL(page.url()).pathname !== "/guest") throw new Error("The registration fallback didn't open the private invitation.");
  await connect(await latestLink());
  if (await page.locator("main").count() !== 1) throw new Error("The guest page has nested main landmarks.");
  await page.getByLabel("Your name for the group").fill("Morgan Guest");
  await screenshot(page, "guest-invitation-desktop.png");
  await page.setViewportSize({ width: 390, height: 844 });
  await assertNoHorizontalScroll(page, "guest invitation");
  await assertMinimumTouchTarget(page.getByRole("button", { name: "Accept invitation" }), "Guest accept");
  await screenshot(page, "guest-invitation-mobile.png");
  await page.getByRole("button", { name: "Accept invitation" }).click();
  await page.getByRole("heading", { name: "You're in, Morgan Guest" }).waitFor();
  const guestApi = await guest.request.get(`${baseUrl}/api/events/${evt.publicId}/my-gift-exchange`);
  if (guestApi.status() !== 401) throw new Error("The guest session authenticated to the ordinary event API.");
  // Mail scanners can follow links, but the first explicit form post is still required.
  const invitations = await api("GET", `/${evt.publicId}/invitations`);
  if (!invitations.find(i => i.publicId === invite.publicId)?.isAccepted) throw new Error("Guest acceptance wasn't saved.");
  await api("POST", `/${evt.publicId}/draw-names`);
  await page.reload();
  await page.getByRole("alert").filter({ hasText: "unavailable" }).waitFor();
  const matchLink = await latestLink();
  await connect(matchLink);
  const gift = page.getByRole("button", { name: "Open my gift", exact: true });
  await gift.waitFor({ state: "visible" });
  if (await page.locator("#guest-match-name").count()) throw new Error("The guest match was rendered before opening.");
  await assertMinimumTouchTarget(gift, "Guest gift opening");
  await screenshot(page, "guest-match-unopened-mobile.png");
  await page.evaluate(() => {
    document.documentElement.setAttribute("data-theme", "dark");
    document.documentElement.setAttribute("data-bs-theme", "dark");
  });
  await screenshot(page, "guest-match-unopened-mobile-dark.png");
  await page.evaluate(() => {
    document.documentElement.setAttribute("data-theme", "light");
    document.documentElement.setAttribute("data-bs-theme", "light");
  });
  await page.setViewportSize({ width: 1280, height: 900 });
  await screenshot(page, "guest-match-unopened-desktop.png");
  await page.emulateMedia({ reducedMotion: "reduce" });
  await gift.focus();
  await page.keyboard.press("Enter");
  const name = page.locator("#guest-match-name");
  await name.waitFor({ state: "visible" });
  await page.waitForLoadState("networkidle");
  if (!(await name.evaluate(element => element === document.activeElement))) throw new Error("The guest reveal didn't focus the drawn name.");
  if (await name.evaluate(element => getComputedStyle(element).animationName) !== "none") throw new Error("The guest reveal ignored reduced motion.");
  await screenshot(page, "guest-match-opened-desktop.png");
  await page.setViewportSize({ width: 390, height: 844 });
  await assertNoHorizontalScroll(page, "guest match");
  await screenshot(page, "guest-match-opened-mobile.png");
  await page.reload();
  if (await page.getByRole("button", { name: "Open my gift", exact: true }).count()) throw new Error("Returning guests had to open their match again.");
  const secondDevice = await browser.newContext({ javaScriptEnabled: false });
  const csrfPage = await secondDevice.newPage();
  await csrfPage.goto(`${baseUrl}/guest`);
  const csrf = await csrfPage.locator('input[name="__RequestVerificationToken"]').first().inputValue();
  const connected = await secondDevice.request.post(`${baseUrl}/guest/access`, {
    form: { token: new URLSearchParams(new URL(matchLink).hash.slice(1)).get("access"), __RequestVerificationToken: csrf },
    maxRedirects: 0
  });
  if (connected.status() !== 302) throw new Error("Second-device guest access couldn't be redeemed.");
  await csrfPage.goto(`${baseUrl}/guest`);
  if (await csrfPage.getByRole("button", { name: "Open my gift", exact: true }).count()) throw new Error("Opening wasn't preserved across devices.");
  await secondDevice.close();
  const organizerPage = await organizer.newPage();
  await organizerPage.goto(`${baseUrl}/events/${evt.publicId}/manage?section=invitations`);
  await organizerPage.waitForLoadState("networkidle");
  if (await organizerPage.locator("#allow-guest-participants").count()) throw new Error("The all-or-nothing guest toggle is back.");
  await organizerPage.locator("#event-invitations-list .invitation-actions-disclosure summary").first().click();
  if (!await organizerPage.getByRole("button", { name: "Resend private access", exact: true }).isEnabled()) {
    throw new Error("The event-management invitation panel did not receive the enabled guest setting.");
  }
  await screenshot(organizerPage, "guest-event-setting.png");
  await organizerPage.goto(`${baseUrl}/events/${evt.publicId}?section=event-invitations`);
  await organizerPage.waitForLoadState("networkidle");
  const revoke = organizerPage.locator("#event-invitations-list").getByRole("button", { name: "Revoke private access", exact: true });
  await organizerPage.locator("#event-invitations-list .invitation-actions-disclosure summary").first().click();
  await revoke.click();
  const dialog = organizerPage.getByRole("dialog", { name: "Revoke private guest access?" });
  await dialog.waitFor({ state: "visible" });
  await screenshot(organizerPage, "guest-revoke-confirmation.png");
  await dialog.getByRole("button", { name: "Keep private access" }).click();
  await dialog.waitFor({ state: "hidden" });
  if (!await revoke.isVisible()) {
    await organizerPage.locator("#event-invitations-list .invitation-actions-disclosure summary").first().click();
  }
  await revoke.click();
  await dialog.getByRole("button", { name: "Revoke private access", exact: true }).click();
  await organizerPage.getByRole("status").filter({ hasText: "Private guest access revoked." }).waitFor();
  await page.reload();
  await page.getByRole("alert").filter({ hasText: "unavailable" }).waitFor();
  await screenshot(page, "guest-access-revoked-mobile.png");
  const declineEvent = await api("POST", "", {
    name: "Plans can change", date: "2026-12-25T18:00:00Z",
    isGiftExchange: true, allowGuestParticipants: true, eventUsers: []
  });
  const declineEmail = `guest-declining-${Date.now()}@example.test`;
  await api("POST", `/${declineEvent.publicId}/invitations/email`, { email: declineEmail });
  await connect(await latestLink(declineEmail));
  await page.getByRole("button", { name: "Decline", exact: true }).click();
  await page.getByRole("heading", { name: "Invitation declined" }).waitFor();
  await organizerPage.goto(`${baseUrl}/events/${declineEvent.publicId}?section=event-invitations`);
  await organizerPage.waitForLoadState("networkidle");
  const declinedInvitation = organizerPage.locator("#event-invitations-list .list-group-item")
    .filter({ hasText: declineEmail });
  await declinedInvitation.locator(".invitation-actions-disclosure summary").click();
  const remove = organizerPage.locator("#event-invitations-list").getByRole("button", { name: "Remove guest", exact: true });
  await remove.waitFor({ state: "visible" });
  await remove.evaluate(element => element.scrollIntoView({ block: "center", behavior: "instant" }));
  const removalBounds = await remove.boundingBox();
  if (!removalBounds || removalBounds.y < 0 || removalBounds.y + removalBounds.height > organizerPage.viewportSize().height) {
    throw new Error("The declined-guest recovery capture did not frame the removal action.");
  }
  await organizerPage.screenshot({ path: path.join(walkthroughDirectory, "guest-declined-invitation-desktop.png") });
  await remove.click();
  await organizerPage.getByRole("dialog", { name: "Remove guest?", exact: true })
    .getByRole("button", { name: "Remove guest", exact: true }).click();
  await organizerPage.getByRole("status").filter({ hasText: "Guest removed from the event." }).waitFor();
  await api("POST", `/${declineEvent.publicId}/invitations/email`, { email: declineEmail });
  if (diagnostics.browserErrors.length) throw new Error(`Guest browser errors: ${diagnostics.browserErrors.join(" | ")}`);
  results.push({ scenario: "account-free-guests", assertions: [
    "email-linked acceptance without registration", "fragment removed before explicit redemption",
    "guest cookie rejected by normal APIs", "private first opening, keyboard focus and reduced motion",
    "persistent opening across devices and without JavaScript", "organizer setting and revocation",
    "desktop/mobile, light/dark and no horizontal overflow", "declined guest removal and reinvitation", "one main landmark"
  ] });
  await organizer.close();
  await guest.close();
}

async function verifyFirstMatchOpening(browser, results) {
  const withoutScripts = await browser.newContext({ javaScriptEnabled: false });
  const plainSignup = await withoutScripts.newPage();
  await plainSignup.goto(`${baseUrl}/Account/Register`);
  if (await plainSignup.getByRole("button", { name: "Show passwords", exact: true }).isVisible()) {
    throw new Error("Registration without JavaScript displays a nonfunctional password toggle.");
  }
  await plainSignup.getByRole("button", { name: "Create account", exact: true }).waitFor({ state: "visible" });
  await withoutScripts.close();
  const anonymous = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const signup = await anonymous.newPage();
  const signupDiagnostics = monitorPage(signup);
  const returnUrl = `/events/${expectedManifest.eventPublicId}/accept-invite?email=${encodeURIComponent(guestEmail)}`;
  await signup.goto(`${baseUrl}/Account/Register?email=${encodeURIComponent(guestEmail)}&ReturnUrl=${encodeURIComponent(returnUrl)}`);
  await signup.getByRole("button", { name: "Show passwords", exact: true }).click();
  for (const label of ["Password", "Confirm password"]) {
    if (await signup.getByLabel(label, { exact: true }).getAttribute("type") !== "text") {
      throw new Error("Show passwords did not reveal both registration fields.");
    }
  }
  await signup.getByRole("button", { name: "Hide passwords", exact: true }).click();
  await signup.getByLabel("Password", { exact: true }).fill("short");
  await signup.getByLabel("Confirm password", { exact: true }).fill("short");
  await signup.getByRole("button", { name: "Create account", exact: true }).click();
  await signup.getByText("Use 6 to 100 characters for your password.", { exact: true }).first().waitFor({ state: "visible" });
  if (await signup.getByLabel("Email", { exact: true }).inputValue() !== guestEmail) {
    throw new Error("Registration validation lost the invitation email.");
  }
  await screenshot(signup, "registration-validation.png");
  await signup.goto(`${baseUrl}/Account/Register?email=${encodeURIComponent(guestEmail)}&ReturnUrl=${encodeURIComponent(returnUrl)}`);
  await screenshot(signup, "registration-desktop.png");
  await assertResponsiveWidths(signup, [
    { width: 320, height: 700 }, { width: 768, height: 900 }, { width: 1024, height: 900 }
  ]);
  await signup.setViewportSize({ width: 390, height: 844 });
  await screenshot(signup, "registration-mobile.png");
  await signup.evaluate(() => {
    document.documentElement.setAttribute("data-theme", "dark");
    document.documentElement.setAttribute("data-bs-theme", "dark");
  });
  await assertTextContrast(signup.getByRole("heading", { name: "Create your account" }), "Dark registration title");
  await screenshot(signup, "registration-mobile-dark.png");
  await anonymous.close();

  const organizer = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const participant = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  await login(organizer, "owner", ownerEmail);
  await login(participant, "friend", friendEmail);
  const json = async (context, method, route, data) => {
    const response = await context.request.fetch(`${baseUrl}/api/events${route}`, { method, data });
    if (!response.ok()) throw new Error(`Match opening ${method} ${route}: ${response.status()} ${await response.text()}`);
    return response.status() === 204 ? null : response.json();
  };
  const evt = await json(organizer, "POST", "", {
    name: "A thoughtful winter exchange",
    date: "2026-12-25T22:00:00Z", budget: 40,
    isGiftExchange: true, useGiftBoxReveal: true, eventUsers: []
  });
  const invite = await json(organizer, "POST", `/${evt.publicId}/invitations/email`, { email: friendEmail });
  await json(participant, "POST", `/invitations/by-public-id/${invite.publicId}/accept`);
  await json(organizer, "POST", `/${evt.publicId}/draw-names`);
  const organizerPage = await organizer.newPage();
  const organizerDiagnostics = monitorPage(organizerPage);
  await organizerPage.goto(`${baseUrl}/events/new`);
  await organizerPage.waitForLoadState("networkidle");
  await verifyCompactEventForm(organizerPage);
  await organizerPage.goto(`${baseUrl}/events/${evt.publicId}/manage`);
  await organizerPage.waitForLoadState("networkidle");
  await organizerPage.getByRole("button", { name: "Save changes", exact: true }).waitFor({ state: "visible" });
  await organizerPage.locator(".exchange-reveal-choice summary").click();
  const revealChoice = organizerPage.getByLabel("Let each person unwrap their match");
  if (!(await revealChoice.isChecked())) throw new Error("The organizer's saved reveal option wasn't selected.");
  await screenshot(organizerPage, "match-reveal-setting.png");
  const page = await participant.newPage();
  const diagnostics = monitorPage(page);
  const captureMatch = async fileName => {
    await page.locator(".gift-match").evaluate(element => {
      const offset = window.innerWidth > 640 ? 88 : 16;
      window.scrollTo({ top: window.scrollY + element.getBoundingClientRect().top - offset, behavior: "instant" });
    });
    await page.screenshot({ path: path.join(walkthroughDirectory, fileName) });
  };
  await page.goto(`${baseUrl}/events/${evt.publicId}`);
  await page.waitForLoadState("networkidle");
  const unopened = page.getByTestId("gift-match-unopened");
  await unopened.waitFor({ state: "visible" });
  if (await page.locator(".gift-match-name").count()) throw new Error("Recipient was displayed before opening the gift.");
  await captureMatch("match-unopened-desktop.png");
  await assertResponsiveWidths(page, [
    { width: 320, height: 900 }, { width: 768, height: 900 }, { width: 1024, height: 900 }
  ]);
  await page.setViewportSize({ width: 390, height: 844 });
  await captureMatch("match-unopened-mobile.png");
  await page.evaluate(() => {
    document.documentElement.setAttribute("data-theme", "dark");
    document.documentElement.setAttribute("data-bs-theme", "dark");
  });
  await assertTextContrast(page.locator(".gift-box-label"), "Dark gift box label");
  await captureMatch("match-unopened-mobile-dark.png");
  await page.emulateMedia({ reducedMotion: "reduce" });
  const open = page.getByRole("button", { name: "Open my gift", exact: true });
  await open.focus();
  await page.keyboard.press("Enter");
  await page.getByTestId("gift-match-opened").waitFor({ state: "visible" });
  await page.waitForFunction(() => document.activeElement?.id === "revealed-match-name");
  if (await page.locator(".gift-match-introduction").evaluate(element => getComputedStyle(element).animationName) !== "none") {
    throw new Error("Reduced-motion match opening still animated.");
  }
  const saved = await json(participant, "GET", `/${evt.publicId}/my-gift-exchange`);
  if (!saved.matchOpenedOn) throw new Error("Match opening was not persisted.");
  await captureMatch("match-opened-mobile.png");
  await page.reload();
  await page.getByTestId("gift-match-opened").waitFor({ state: "visible" });
  if (await page.getByRole("button", { name: "Open my gift", exact: true }).count()) {
    throw new Error("Repeat visits make the participant open the same gift again.");
  }
  await page.setViewportSize({ width: 1280, height: 900 });
  await captureMatch("match-opened-desktop.png");

  const secondDevice = await browser.newContext();
  await login(secondDevice, "friend", friendEmail);
  const secondPage = await secondDevice.newPage();
  await secondPage.goto(`${baseUrl}/events/${evt.publicId}`);
  await secondPage.getByTestId("gift-match-opened").waitFor({ state: "visible" });
  if (await secondPage.getByRole("button", { name: "Open my gift", exact: true }).count()) {
    throw new Error("Match opening did not survive a new browser session.");
  }
  await secondDevice.close();
  await json(organizer, "POST", `/${evt.publicId}/reset-gift-exchange`);
  await json(organizer, "POST", `/${evt.publicId}/draw-names`);
  await page.reload();
  await unopened.waitFor({ state: "visible" });
  await organizerPage.reload();
  const saveEvent = organizerPage.getByRole("button", { name: "Save changes", exact: true });
  const eventDate = organizerPage.locator("#date");
  await saveEvent.click({ trial: true });
  await eventDate.fill("");
  await organizerPage.getByText("Choose a date for your event.", { exact: true }).waitFor({ state: "visible" });
  await eventDate.fill("2026-12-26");
  await saveEvent.click();
  await organizerPage.getByText("Event changes saved.", { exact: true }).waitFor({ state: "visible" });
  await organizerPage.reload();
  await saveEvent.click({ trial: true });
  if (await eventDate.inputValue() !== "2026-12-26") {
    throw new Error("The edited event date did not survive reloading the editor.");
  }
  const rescheduled = await json(organizer, "GET", `/${evt.publicId}`);
  if (new Date(rescheduled.date).toISOString() !== "2026-12-26T22:00:00.000Z") {
    throw new Error("Rescheduling the event changed its time of day.");
  }

  await organizerPage.locator(".exchange-reveal-choice summary").click();
  await revealChoice.uncheck();
  await saveEvent.click();
  await organizerPage.getByText("Event changes saved.", { exact: true }).waitFor({ state: "visible" });
  if ((await json(organizer, "GET", `/${evt.publicId}`)).useGiftBoxReveal !== false) {
    throw new Error("The organizer's reveal choice did not save through the event form.");
  }
  await page.reload();
  await page.getByTestId("gift-match-opened").waitFor({ state: "visible" });
  if (await page.getByRole("button", { name: "Open my gift", exact: true }).count()) {
    throw new Error("Turning off the event option still requires gift opening.");
  }
  if (signupDiagnostics.browserErrors.length || signupDiagnostics.failedResponses.length ||
      diagnostics.browserErrors.length || diagnostics.failedResponses.length ||
      organizerDiagnostics.browserErrors.length || organizerDiagnostics.failedResponses.length) {
    throw new Error(`Registration/reveal browser errors: ${JSON.stringify({ signupDiagnostics, diagnostics })}`);
  }
  await organizer.close();
  await participant.close();
  results.push({
    scenario: "registration-and-first-match",
    assertions: [
      "visible labels, optional password visibility and specific validation retain invitation context",
      "registration at desktop, tablet and mobile widths in both themes",
      "optional first-open box does not display the recipient before interaction",
      "keyboard reveal focuses the drawn name and respects reduced motion",
      "opening persists across reloads and a second browser session",
      "editing the event date saves the selected day and preserves the existing time",
      "a new draw has a fresh gift while disabling the option shows the match directly"
    ]
  });
}

async function verifyFamilyExchangeJourney(browser, results) {
  const anonymous = await browser.newContext({ viewport: { width: 1280, height: 800 } });
  const signupPage = await anonymous.newPage();
  const signupDiagnostics = monitorPage(signupPage);
  const invitationRoute = `/events/${expectedManifest.eventPublicId}/accept-invite?email=${encodeURIComponent(guestEmail)}`;
  await signupPage.goto(`${baseUrl}${invitationRoute}`);
  await signupPage.getByRole("link", { name: "Create account", exact: true }).click();
  if (await signupPage.getByLabel("Email", { exact: true }).inputValue() !== guestEmail) {
    throw new Error("Event invitation signup lost the invited email address.");
  }
  if (await signupPage.getByRole("button", { name: "Continue with Google" })
    .evaluate(button => button.form.elements.ReturnUrl.value) !== invitationRoute) {
    throw new Error("Provider signup did not preserve the invitation destination.");
  }
  await screenshot(signupPage, "family-invitation-signup.png");
  await signupPage.setViewportSize({ width: 390, height: 844 });
  await screenshot(signupPage, "family-invitation-signup-mobile.png");
  await signupPage.locator(".auth-switch").getByRole("link", { name: "Sign in", exact: true }).click();
  const loginUrl = new URL(signupPage.url());
  if (loginUrl.searchParams.get("ReturnUrl") !== invitationRoute ||
      await signupPage.getByLabel("Email", { exact: true }).inputValue() !== guestEmail) {
    throw new Error("Switching to sign in lost the invitation or email.");
  }
  if (await signupPage.getByRole("button", { name: "Continue with Google" })
    .evaluate(button => button.form.elements.ReturnUrl.value) !== invitationRoute) {
    throw new Error("Provider sign-in did not preserve the invitation destination.");
  }
  if (await signupPage.getByText("Single sign-on", { exact: true }).count()) {
    throw new Error("Guest sign-in still uses identity-provider jargon.");
  }
  await anonymous.close();

  const organizer = await browser.newContext({ viewport: { width: 1280, height: 800 } });
  const guest = await browser.newContext({ viewport: { width: 1280, height: 800 } });
  await login(organizer, "owner", ownerEmail);
  await login(guest, "guest", guestEmail);
  const requestJson = async (context, method, route, data) => {
    const response = await context.request.fetch(`${baseUrl}${route}`, { method, data });
    if (!response.ok()) {
      throw new Error(`Family journey ${method} ${route}: ${response.status()} ${await response.text()}`);
    }
    return response.status() === 204 ? null : response.json();
  };
  const event = await requestJson(organizer, "POST", "/api/events", {
    name: "Family practice exchange",
    description: "Bring one thoughtful gift. The organizer handles the draw.",
    date: "2026-12-25T18:00:00Z",
    budget: 40,
    isGiftExchange: true,
    giftExchangeStyle: "SecretSanta",
    eventUsers: []
  });
  await requestJson(organizer, "POST", `/api/events/${event.publicId}/invitations/email`, {
    email: ` ${guestEmail.toUpperCase()} `
  });
  const page = await guest.newPage();
  const diagnostics = monitorPage(page);
  await page.goto(`${baseUrl}/events/${event.publicId}/accept-invite?email=${encodeURIComponent(guestEmail)}`);
  await page.getByRole("button", { name: "Accept invite", exact: true }).click();
  await page.getByRole("link", { name: "Continue and add my wishlist" }).click();
  await page.getByTestId("participant-add-wishlist").waitFor({ state: "visible" });
  await page.getByRole("link", { name: "Add my wishlist", exact: true }).click();
  const manager = page.locator(".event-wishlist-manager");
  await manager.getByRole("button", { name: "Create a wishlist for this event", exact: true }).click();
  await manager.getByTestId("event-wishlist-sharing").waitFor({ state: "visible" });
  if (await manager.getByRole("radio").count() ||
      await manager.getByLabel("Let invited people add ideas to this list").count()) {
    throw new Error("Event wishlist creation offers irrelevant sharing or collaboration choices.");
  }
  const name = manager.getByLabel("Wishlist name");
  if (await name.inputValue() !== "My gift ideas") {
    throw new Error("New guests must still invent a wishlist name.");
  }
  await name.focus();
  await manager.scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(walkthroughDirectory, "family-event-wishlist-form.png") });
  await assertResponsiveWidths(page, [
    { width: 320, height: 568 },
    { width: 768, height: 900 },
    { width: 1024, height: 900 }
  ]);
  await page.setViewportSize({ width: 390, height: 844 });
  await manager.scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(walkthroughDirectory, "family-event-wishlist-form-mobile.png") });
  await manager.getByRole("button", { name: "Create wishlist", exact: true }).click();
  await manager.getByRole("link", { name: "Add my first gift idea", exact: true }).waitFor({ state: "visible" });
  await page.getByTestId("participant-add-wishlist").getByRole("link", { name: "Add gift ideas" })
    .waitFor({ state: "visible" });
  if (await page.getByTestId("participant-wishlist-shared").count()) {
    throw new Error("An empty wishlist is being described as ready.");
  }
  await manager.getByRole("link", { name: "Add my first gift idea", exact: true }).click();
  await page.getByLabel("Name", { exact: true }).fill("A cozy family board game");
  await chooseAddAction(page, "Add item");
  await page.getByText("A cozy family board game", { exact: true }).first().waitFor({ state: "visible" });
  await page.goto(`${baseUrl}/events/${event.publicId}`);
  await page.getByTestId("participant-wishlist-shared").waitFor({ state: "visible" });
  const sharedLists = await requestJson(guest, "GET", `/api/events/${event.publicId}/wishlists`);
  const myList = sharedLists.find(list => list.name === "My gift ideas");
  if (!myList || myList.isPrivate || myList.isCollaborative || !myList.isFriendsOnly ||
      !myList.items.some(item => item.name === "A cozy family board game")) {
    throw new Error(`Guest gift ideas were not shared correctly: ${JSON.stringify(sharedLists)}`);
  }

  const ownLists = page.locator(".event-wishlist-manager section").first();
  const remove = ownLists.getByRole("button", { name: "Remove", exact: true });
  await remove.click();
  const dialog = page.getByRole("dialog", { name: "Remove wishlist" });
  await dialog.getByRole("button", { name: "Keep wishlist" }).waitFor({ state: "visible" });
  await page.keyboard.press("Escape");
  await dialog.waitFor({ state: "hidden" });
  if (!(await remove.evaluate(element => element === document.activeElement))) {
    throw new Error("Wishlist removal did not restore keyboard focus.");
  }
  await remove.click();
  await dialog.getByRole("button", { name: "Keep wishlist" }).waitFor({ state: "visible" });
  // Mutate only after the dialog is interactive, not during prerender-to-client activation.
  await requestJson(guest, "DELETE", `/api/events/${event.publicId}/wishlists/${myList.publicId}`);
  await dialog.getByRole("button", { name: "Remove", exact: true }).click();
  await dialog.getByRole("alert").waitFor({ state: "visible" });
  await screenshot(page, "family-wishlist-removal-recovery-mobile.png");
  await dialog.getByRole("button", { name: "Keep wishlist" }).click();
  await requestJson(guest, "POST", `/api/events/${event.publicId}/wishlists/attach`, { wishlistPublicId: myList.publicId });
  await page.goto(`${baseUrl}/events/${event.publicId}`);
  await page.getByTestId("participant-wishlist-shared").waitFor({ state: "visible" });
  await page.setViewportSize({ width: 1280, height: 800 });
  await screenshot(page, "family-event-ready.png");
  await page.setViewportSize({ width: 390, height: 844 });
  await screenshot(page, "family-event-ready-mobile.png");
  await page.evaluate(() => {
    document.documentElement.setAttribute("data-theme", "dark");
    document.documentElement.setAttribute("data-bs-theme", "dark");
  });
  await screenshot(page, "family-event-ready-mobile-dark.png");

  const outsider = await browser.newContext();
  await login(outsider, "friend", friendEmail);
  const denied = await outsider.request.get(`${baseUrl}/api/events/${event.publicId}/wishlists`);
  if (denied.status() !== 403) {
    throw new Error("Someone outside the exchange could read guest wishlists.");
  }
  const regularWishlistDenied = await outsider.request.get(`${baseUrl}/api/wishlists/${myList.publicId}`);
  if (regularWishlistDenied.status() !== 403) {
    throw new Error("Someone outside the exchange could read the guest's event-only list through the wishlist API.");
  }
  await outsider.close();
  const expectedRemovalFailure = `${baseUrl}/api/events/${event.publicId}/wishlists/${myList.publicId}`;
  const unexpectedResponses = diagnostics.failedResponses.filter(response =>
    response !== `404 ${expectedRemovalFailure}`);
  // In WebAssembly the expected removal failure is a browser request, so Chromium also logs it once to the console.
  let expectedRemovalConsoleErrors = diagnostics.failedResponses.length - unexpectedResponses.length;
  const unexpectedBrowserErrors = diagnostics.browserErrors.filter(error => {
    if (expectedRemovalConsoleErrors > 0 &&
        error === "Failed to load resource: the server responded with a status of 404 (Not Found)") {
      expectedRemovalConsoleErrors--;
      return false;
    }
    return true;
  });
  if (signupDiagnostics.browserErrors.length || signupDiagnostics.failedResponses.length ||
      unexpectedBrowserErrors.length || unexpectedResponses.length) {
    throw new Error(`Family journey browser errors: ${JSON.stringify({
      signupDiagnostics, browserErrors: unexpectedBrowserErrors, unexpectedResponses
    })}`);
  }
  await organizer.close();
  await guest.close();
  results.push({
    scenario: "family-exchange",
    assertions: [
      "guest signup and sign-in preserve the invited email and destination",
      "email invitation finds existing accounts case-insensitively and trims whitespace",
      "accepting leads directly to event wishlist creation without friending",
      "event wishlist form has a sensible name, correct sharing and no irrelevant privacy choices",
      "empty wishlists prompt for ideas instead of claiming readiness",
      "first gift idea persists and makes the participant ready",
      "wishlist removal traps and restores keyboard focus and keeps stale-operation errors visible",
      "guest forms and readiness work at 320, 390, 768, 1024 and 1280px in light and dark themes",
      "outsiders cannot read event wishlists"
    ]
  });
}

async function verifyDevelopmentLoginJourney(browser, results) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  const diagnostics = monitorPage(page);
  const visitedRoutes = [];

  const invite = encodeURIComponent("invited@example.com|inviter-id");
  const registrationReturnUrl = "/events";
  await visit(
    page,
    `/Account/Register?invite=${invite}&ReturnUrl=${encodeURIComponent(registrationReturnUrl)}`,
    "Invitations are tied to the address",
    visitedRoutes
  );
  await assertVisible(page, "invited@example.com");
  const invitedEmailInput = page.locator('input[name="Input.Email"]');
  if (await invitedEmailInput.getAttribute("type") !== "hidden") {
    throw new Error("Invited registration exposed an editable email field.");
  }
  await page.getByRole("button", { name: "Continue with Google" }).focus();
  await page.keyboard.press("Tab");
  if (await page.evaluate(() => document.activeElement?.id) !== "Input.Password") {
    throw new Error("Keyboard navigation did not reach the invited registration password after the provider.");
  }
  await assertVisible(page, "Use 6 to 100 characters with an uppercase letter, lowercase letter, number, and symbol.");
  await page.getByRole("button", { name: "Create account" }).waitFor({ state: "visible" });
  const registrationLoginLink = page.locator(".auth-switch").getByRole("link", { name: "Sign in", exact: true });
  await registrationLoginLink.waitFor({ state: "visible" });
  const loginDestination = new URL(await registrationLoginLink.getAttribute("href"), baseUrl);
  if (loginDestination.searchParams.get("ReturnUrl") !== registrationReturnUrl) {
    throw new Error("Registration login navigation did not preserve the requested destination.");
  }
  await screenshot(page, "invited-registration.png");
  await assertResponsiveWidths(page, [
    { width: 320, height: 568 },
    { width: 768, height: 600 },
    { width: 1024, height: 700 }
  ]);
  await page.setViewportSize({ width: 390, height: 844 });
  await screenshot(page, "invited-registration-mobile.png");
  await page.setViewportSize({ width: 1280, height: 900 });

  await visit(page, "/Account/Login", "Local demo accounts", visitedRoutes);
  await page.getByRole("button", { name: "Continue with Google" }).focus();
  await page.keyboard.press("Tab");
  if (await page.evaluate(() => document.activeElement?.id) !== "Input.Email") {
    throw new Error("Keyboard navigation did not reach the login email after the provider.");
  }
  await assertVisible(page, "Avoid this on shared devices.");
  await assertVisible(page, "Need help signing in?");
  await page.getByRole("link", { name: "Reset your password" }).waitFor({ state: "visible" });
  await screenshot(page, "login.png");

  await visit(page, "/Account/ForgotPassword", "Request a secure link", visitedRoutes);
  await assertVisible(page, "If an eligible account matches");
  await page.getByRole("button", { name: "Send reset link" }).waitFor({ state: "visible" });
  await page.getByRole("link", { name: "Back to sign in" }).waitFor({ state: "visible" });
  await screenshot(page, "account-recovery.png");

  await visit(page, "/Account/ResetPassword?Code=dGVzdA", "Choose a new password", visitedRoutes);
  await assertVisible(page, "Use 6 to 100 characters with an uppercase letter, lowercase letter, number, and symbol.");
  await page.getByRole("button", { name: "Save new password" }).waitFor({ state: "visible" });

  await page.setViewportSize({ width: 390, height: 844 });
  await visit(page, "/Account/ResendEmailConfirmation", "Request a new confirmation link", visitedRoutes);
  await assertVisible(page, "For privacy, the result is the same");
  await page.getByRole("button", { name: "Send confirmation email" }).waitFor({ state: "visible" });
  await screenshot(page, "account-recovery-mobile.png");
  await assertResponsiveWidths(page, [
    { width: 320, height: 568 },
    { width: 768, height: 600 },
    { width: 1024, height: 700 }
  ]);

  await page.setViewportSize({ width: 1280, height: 900 });
  await visit(page, "/Account/Login", "Local demo accounts", visitedRoutes);
  await page.getByRole("button", { name: "Sign in as AlexDemo (organizer)" }).click();
  await assertVisible(page, "AlexDemo");

  if (diagnostics.browserErrors.length > 0) {
    throw new Error(`Development login browser errors: ${diagnostics.browserErrors.join(" | ")}`);
  }
  if (diagnostics.failedResponses.length > 0) {
    throw new Error(`Development login failed responses: ${diagnostics.failedResponses.join(" | ")}`);
  }

  results.push({
    scenario: "development-login",
    visitedRoutes,
    assertions: [
      "login session safety and recovery navigation",
      "registration password guidance and sign-in navigation",
      "private password-recovery guidance",
      "password reset requirements and outcome",
      "confirmation-email privacy and recovery"
    ]
  });
  await context.close();
}

async function verifyGuestJourney(browser, manifest, securityFixture, results) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  const diagnostics = monitorPage(page);
  const visitedRoutes = [];
  const loginStatus = await login(context, "guest", guestEmail);

  const activity = await recordDashboardWelcomeStates(page);
  await visit(page, "/", "Your gift season, together.", visitedRoutes);
  const firstRunWelcome = page.locator(".dashboard-hero[data-welcome='FirstRun']");
  await firstRunWelcome.getByText("Welcome to OpenWish").waitFor({ state: "visible" });
  await assertDashboardWelcomeSurvivesHydration(page, activity);
  await assertDashboardContentSurvivesHydration(page);
  await firstRunWelcome.getByText("You're invited to Holiday Gift Exchange.", { exact: false })
    .waitFor({ state: "visible" });
  const reviewInvitation = firstRunWelcome.getByRole("link", { name: "Review invitation" });
  if (await reviewInvitation.getAttribute("href") !== `/events/${manifest.eventPublicId}`) {
    throw new Error("The first-run welcome did not link to the pending invitation.");
  }
  if (await firstRunWelcome.getByRole("link", { name: "Create a wishlist" }).count() !== 1) {
    throw new Error("The first-run welcome did not offer to create a wishlist.");
  }
  const firstDashboardAction = page.locator(".action-grid .action-tile").first();
  if ((await firstDashboardAction.textContent())?.includes("Create your first wishlist") !== true ||
      await firstDashboardAction.getAttribute("href") !== "/wishlists/new") {
    throw new Error("The first-run dashboard did not prioritize creating a first wishlist.");
  }
  await screenshot(page, "home-first-run.png");
  await page.setViewportSize({ width: 390, height: 844 });
  await assertResponsiveWidths(page, [{ width: 390, height: 844 }]);
  await screenshot(page, "home-first-run-mobile.png");
  await assertDashboardWelcomeWrapsLongNames(
    page,
    ".dashboard-hero[data-welcome='FirstRun']",
    [".dashboard-hero-copy > p:not(.welcome-note)"],
    "The first-run mobile dashboard welcome"
  );
  await page.setViewportSize({ width: 1280, height: 900 });

  const forbiddenSeed = await context.request.post(`${baseUrl}/auth/dev-seed`);
  if (forbiddenSeed.status() !== 403) {
    throw new Error(`Guest seed attempt returned ${forbiddenSeed.status()}, expected 403.`);
  }

  const forbiddenDelete = await context.request.delete(
    `${baseUrl}/api/wishlists/${manifest.privateWishlistPublicId}`
  );
  if (forbiddenDelete.status() !== 403) {
    throw new Error(`Cross-user wishlist deletion returned ${forbiddenDelete.status()}, expected 403.`);
  }

  const guestEventResponse = await context.request.get(
    `${baseUrl}/api/events/${manifest.eventPublicId}`
  );
  if (!guestEventResponse.ok()) {
    throw new Error(`Guest event lookup returned ${guestEventResponse.status()}.`);
  }
  const guestEvent = await guestEventResponse.json();

  const sharedWishlistResponse = await context.request.get(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}`
  );
  if (!sharedWishlistResponse.ok()) {
    throw new Error(`Shared wishlist lookup returned ${sharedWishlistResponse.status()}.`);
  }
  const sharedWishlist = await sharedWishlistResponse.json();
  if (sharedWishlist.event !== null) {
    throw new Error("Event metadata was disclosed through a wishlist to a non-member.");
  }

  const forbiddenEventUpdate = await context.request.put(
    `${baseUrl}/api/events/${manifest.eventPublicId}`,
    { data: { ...guestEvent, name: "Unauthorized update" } }
  );
  if (forbiddenEventUpdate.status() !== 403) {
    throw new Error(`Cross-user event update returned ${forbiddenEventUpdate.status()}, expected 403.`);
  }

  const forbiddenEventDelete = await context.request.delete(
    `${baseUrl}/api/events/${manifest.eventPublicId}`
  );
  if (forbiddenEventDelete.status() !== 403) {
    throw new Error(`Cross-user event deletion returned ${forbiddenEventDelete.status()}, expected 403.`);
  }

  for (const route of [
    `/api/events/${manifest.eventPublicId}/invitations`,
    `/api/events/${manifest.eventPublicId}/pairing-rules`,
    `/api/events/${manifest.eventPublicId}/wishlists`
  ]) {
    const response = await context.request.get(`${baseUrl}${route}`);
    if (response.status() !== 403) {
      throw new Error(`Unauthorized event metadata request to ${route} returned ${response.status()}.`);
    }
  }

  const crossUserNotification = await context.request.put(
    `${baseUrl}/api/notifications/${securityFixture.notificationPublicId}/read`
  );
  if (crossUserNotification.status() !== 404) {
    throw new Error(
      `Cross-user notification mutation returned ${crossUserNotification.status()}, expected 404.`
    );
  }

  const guestItemsResponse = await context.request.get(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items`
  );
  const guestItems = await guestItemsResponse.json();
  const forbiddenPinResponse = await context.request.put(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items/${guestItems[0].publicId}/pin`,
    { data: { isPinned: true } }
  );
  if (forbiddenPinResponse.status() !== 403) {
    throw new Error(
      `Non-owner pin request returned ${forbiddenPinResponse.status()}, expected 403.`
    );
  }
  const forbiddenReorderResponse = await context.request.put(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items/order`,
    { data: { orderedItemPublicIds: guestItems.map(item => item.publicId) } }
  );
  if (forbiddenReorderResponse.status() !== 403) {
    throw new Error(`Non-owner reorder request returned ${forbiddenReorderResponse.status()}, expected 403.`);
  }
  const anonymousReservation = guestItems.flatMap(item => item.reservations ?? [])
    .find(reservation => reservation.isAnonymous);
  if (!anonymousReservation ||
      anonymousReservation.userId !== "" ||
      anonymousReservation.user !== null) {
    throw new Error("Anonymous reservation disclosed the reserving user's identity.");
  }

  await visit(page, "/events", "Pending Invitations", visitedRoutes);
  await assertVisible(page, "Holiday Gift Exchange");
  const pendingInvitations = page.locator(".pending-invitations-card");
  if (await pendingInvitations.getAttribute("aria-busy") !== "false") {
    throw new Error("Pending invitations did not finish loading.");
  }
  await pendingInvitations.getByRole("button", { name: "Accept" }).waitFor({ state: "visible" });
  await pendingInvitations.getByRole("button", { name: "Decline" }).waitFor({ state: "visible" });
  await screenshot(page, "pending-invitations.png");
  const pendingInvitationResponse = await context.request.get(
    `${baseUrl}/api/events/invitations/pending`
  );
  if (!pendingInvitationResponse.ok()) {
    throw new Error(`Pending invitation lookup returned ${pendingInvitationResponse.status()}.`);
  }
  const pendingInvitationData = await pendingInvitationResponse.json();
  if (pendingInvitationData.length !== 1 || !pendingInvitationData[0]?.publicId) {
    throw new Error(`Expected one seeded pending invitation, received ${JSON.stringify(pendingInvitationData)}.`);
  }
  const invitationPublicId = pendingInvitationData[0].publicId;

  const manageRedirectResponse = await page.goto(
    `${baseUrl}/events/${manifest.eventPublicId}/manage`,
    { waitUntil: "domcontentloaded" }
  );
  if (!manageRedirectResponse?.ok()) {
    throw new Error(`Pending invitee event management returned ${manageRedirectResponse?.status() ?? "no response"}.`);
  }
  await page.waitForURL(`${baseUrl}/events/${manifest.eventPublicId}`);
  await assertVisible(page, "Accept your invitation to join");
  visitedRoutes.push(new URL(page.url()).pathname);
  await visit(page, `/events/${manifest.eventPublicId}`, "Accept your invitation to join", visitedRoutes);
  if (await page.getByText("You're in this gift exchange.").isVisible()) {
    throw new Error("Pending invitee was incorrectly shown accepted-participant guidance.");
  }
  await page.getByRole("link", { name: "Review invitation" }).click();
  await assertVisible(page, "You're almost in!");
  await assertVisible(page, "Accept invite");
  const invitationHost = await page.getByText(/^\s*Hosted by /).first().innerText();
  if (invitationHost.includes("??") || invitationHost.includes("_event") || !/Hosted by \S+/.test(invitationHost)) {
    throw new Error(`The invitation page showed a malformed host line: ${invitationHost}`);
  }
  await page.getByRole("button", { name: "Decline invite" }).click();
  const declineInvitationDialog = page.getByRole("dialog", { name: "Decline invitation" });
  await declineInvitationDialog.getByText("The host will see that you declined").waitFor({ state: "visible" });
  await screenshot(page, "invitation-decline-dialog.png", false);
  await declineInvitationDialog.getByRole("button", { name: "Keep invitation" }).click();
  await page.getByRole("button", { name: "Accept invite" }).click();
  await assertVisible(page, "Continue and add my wishlist");
  const invitationOutcomes = await page.getByTestId("invitation-outcome").count();
  if (invitationOutcomes !== 1 || await page.getByText(/You're (in!|part of)/).count() !== 1) {
    throw new Error(`Accepting an invitation should show exactly one outcome message, found ${invitationOutcomes}.`);
  }
  await screenshot(page, "invitation-accepted.png", false);
  await page.setViewportSize({ width: 390, height: 844 });
  await screenshot(page, "invitation-accepted-mobile.png", false);
  await page.setViewportSize({ width: 1280, height: 900 });

  const repeatedAcceptance = await context.request.post(
    `${baseUrl}/api/events/invitations/by-public-id/${invitationPublicId}/accept`
  );
  if (!repeatedAcceptance.ok()) {
    throw new Error(`Repeated invitation acceptance returned ${repeatedAcceptance.status()}.`);
  }
  const refreshedInvitations = await context.request.get(
    `${baseUrl}/api/events/invitations/pending`
  );
  if (!refreshedInvitations.ok()) {
    throw new Error(`Refreshed pending invitation lookup returned ${refreshedInvitations.status()}.`);
  }
  if ((await refreshedInvitations.json())
    .some(invitation => invitation.publicId === invitationPublicId)) {
    throw new Error("An accepted invitation remained in the pending invitation response.");
  }

  await visit(page, `/wishlists/${manifest.wishlistPublicId}`, "Family Gift Ideas", visitedRoutes);
  await assertVisible(page, "Reserved");
  const rankedSeedItems = guestItems
    .filter(item => [
      "Noise-Cancelling Headphones",
      "Cast-Iron Dutch Oven",
      "National Park Pass"
    ].includes(item.name))
    .map(item => item.name)
    .join("|");
  if (rankedSeedItems !==
      "Noise-Cancelling Headphones|Cast-Iron Dutch Oven|National Park Pass") {
    throw new Error(
      `A shopper did not receive the owner's saved wishlist order: ${rankedSeedItems}.`
    );
  }
  if (await page.getByRole("button", {
    name: "Remove Noise-Cancelling Headphones from most wanted"
  }).count() !== 0) {
    throw new Error("A shopper received an owner-only most-wanted control.");
  }
  await page.getByText("Most wanted", { exact: true }).first().waitFor({ state: "visible" });
  const guestVisibleCount = Number(await page.locator(".stats-dashboard .stat-value").first().textContent());
  await page.getByRole("button", { name: "Filters", exact: true }).click();
  await page.getByRole("button", { name: "Reserved", exact: true }).click();
  await page.getByRole("button", { name: "Available", exact: true }).click();
  await page.getByRole("status").filter({
    hasText: `${guestVisibleCount} of ${guestVisibleCount} wishlist items shown.`
  })
    .waitFor({ state: "attached" });
  await page.getByRole("button", { name: "Clear all", exact: true }).click();
  await page.getByRole("button", { name: "Filters", exact: true }).click();
  await page.getByRole("button", { name: "Grid view" }).click();
  const guestGridCard = page.locator(".wishlist-item-card").filter({ hasText: "Cast-Iron Dutch Oven" });
  const ownerSubtitle = (await page.getByTestId("wishlist-owner").innerText()).trim();
  if (ownerSubtitle !== "AlexDemo's wishlist") {
    throw new Error(`A shared wishlist did not name its owner: ${ownerSubtitle}`);
  }
  await screenshot(page, "wishlist-shopper-grid.png");
  await guestGridCard.getByRole("button", { name: "Reserve gift" }).click();
  await guestGridCard.locator(".item-coordination").waitFor({ state: "visible" });
  await page.getByRole("button", { name: "Grid view", pressed: true }).waitFor({ state: "visible" });
  await guestGridCard.getByRole("button", { name: "Hide gift details" }).click();
  await guestGridCard.locator(".item-coordination").waitFor({ state: "detached" });
  await page.getByRole("button", { name: "List view" }).click();
  const privateCollaboratorItemName = `Private collaborator item ${Date.now()}`;
  await page.getByRole("button", { name: "Add item" }).first().click();
  const privateItemDialog = page.getByRole("dialog", { name: "Add item" });
  await privateItemDialog.getByLabel("Name").fill(privateCollaboratorItemName);
  await chooseAddAction(privateItemDialog, "Add item");
  await privateItemDialog.waitFor({ state: "detached" });
  await page.getByRole("alert")
    .filter({ hasText: `${privateCollaboratorItemName} added to the wishlist.` })
    .waitFor({ state: "visible" });
  await page.getByText(privateCollaboratorItemName, { exact: true }).waitFor({ state: "visible" });
  await page.getByRole("button", { name: `Edit ${privateCollaboratorItemName}` }).click();
  const privateItemEditDialog = page.getByRole("dialog", { name: "Edit item" });
  await privateItemEditDialog.getByLabel("Keep this idea private").check();
  await privateItemEditDialog.getByRole("button", { name: "Save changes" }).click();
  await privateItemEditDialog.waitFor({ state: "detached" });
  await page.getByRole("alert")
    .filter({ hasText: `Changes to ${privateCollaboratorItemName} saved.` })
    .waitFor({ state: "visible" });
  if (await page.getByText(privateCollaboratorItemName, { exact: true }).isVisible()) {
    throw new Error("A collaborator's private item bypassed viewer filtering after editing.");
  }
  const guestItemsAfterPrivateAddResponse = await context.request.get(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items`
  );
  if (!guestItemsAfterPrivateAddResponse.ok()) {
    throw new Error(
      `Guest item reconciliation returned ${guestItemsAfterPrivateAddResponse.status()}.`
    );
  }
  const guestItemsAfterPrivateAdd = await guestItemsAfterPrivateAddResponse.json();
  if (guestItemsAfterPrivateAdd.some(item => item.name === privateCollaboratorItemName)) {
    throw new Error("A collaborator's private item was disclosed by the viewer-filtered items API.");
  }
  const ownerVerificationContext = await browser.newContext();
  await login(ownerVerificationContext, "owner", ownerEmail);
  const ownerItemsResponse = await ownerVerificationContext.request.get(
    `${baseUrl}/api/wishlists/${manifest.wishlistPublicId}/items`
  );
  if (!ownerItemsResponse.ok()) {
    throw new Error(`Owner item verification returned ${ownerItemsResponse.status()}.`);
  }
  const ownerItems = await ownerItemsResponse.json();
  const privateCollaboratorItem = ownerItems.find(item => item.name === privateCollaboratorItemName);
  if (!privateCollaboratorItem?.isPrivate) {
    throw new Error("The private collaborator item was not persisted for the wishlist owner.");
  }
  await ownerVerificationContext.close();
  const dutchOvenRow = page.locator("tr").filter({ hasText: "Cast-Iron Dutch Oven" });
  await dutchOvenRow.getByRole("button", { name: "Show gift options for Cast-Iron Dutch Oven" }).click();
  const giftCoordination = page.getByRole("region", {
    name: "Gift coordination for Cast-Iron Dutch Oven"
  });
  const dutchOvenComposer = giftCoordination.getByLabel("Add a comment");
  const dutchOvenComposerId = await dutchOvenComposer.getAttribute("id");
  const parkPassRow = page.locator("tr").filter({ hasText: "National Park Pass" });
  await parkPassRow.getByRole("button", { name: "Show gift options for National Park Pass" }).click();
  const parkPassCoordination = page.getByRole("region", {
    name: "Gift coordination for National Park Pass"
  });
  const parkPassComposerId = await parkPassCoordination.getByLabel("Add a comment").getAttribute("id");
  if (!dutchOvenComposerId?.startsWith("commentText-") ||
      !parkPassComposerId?.startsWith("commentText-") ||
      dutchOvenComposerId === parkPassComposerId) {
    throw new Error(
      `Wishlist comment composers did not have item-specific IDs: ${dutchOvenComposerId}, ${parkPassComposerId}`
    );
  }
  await giftCoordination.getByRole("button", { name: "Reserve this item" }).click();
  await giftCoordination.getByRole("status").filter({
    hasText: "Item reserved. Other shoppers can see that it is taken."
  }).waitFor({ state: "attached" });
  await dutchOvenRow.getByText("Reserved by you", { exact: true }).waitFor({ state: "visible" });
  const myReservedStat = page.getByRole("button", { name: "Show items reserved by you" });
  if ((await myReservedStat.locator(".stat-value").textContent())?.trim() !== "1") {
    throw new Error("The shopper's reserved count did not update after reserving.");
  }
  const cancelReservation = giftCoordination.getByRole("button", { name: "Cancel reservation" });
  await cancelReservation.hover();
  for (const theme of ["dark", "light"]) {
    await page.evaluate(value => document.documentElement.setAttribute("data-theme", value), theme);
    await assertTextContrast(cancelReservation, `Cancel reservation hover in ${theme} theme`);
    await screenshot(page, `reservation-hover-${theme}.png`, false);
  }
  await cancelReservation.click();
  const reservationDialog = giftCoordination.getByRole("alertdialog", { name: "Release this reservation?" });
  await reservationDialog.waitFor({ state: "visible" });
  if (!(await reservationDialog.getByRole("button", { name: "Keep reservation" })
    .evaluate(element => element === document.activeElement))) {
    throw new Error("Reservation cancellation did not focus its safe action.");
  }
  await screenshot(page, "reservation-cancel-confirmation.png");
  await page.setViewportSize({ width: 390, height: 844 });
  await assertMinimumTouchTarget(
    reservationDialog.getByRole("button", { name: "Keep reservation" }),
    "Mobile keep-reservation action"
  );
  await assertMinimumTouchTarget(
    reservationDialog.getByRole("button", { name: "Release reservation" }),
    "Mobile release-reservation action"
  );
  await screenshot(page, "reservation-cancel-confirmation-mobile.png");
  await page.setViewportSize({ width: 1280, height: 900 });
  await reservationDialog.getByRole("button", { name: "Keep reservation" }).click();
  await reservationDialog.waitFor({ state: "detached" });
  if (!(await cancelReservation.evaluate(element => element === document.activeElement))) {
    throw new Error("Keeping a reservation did not restore focus to the cancellation trigger.");
  }
  await cancelReservation.click();
  await giftCoordination.getByRole("button", { name: "Release reservation" }).click();
  await giftCoordination.getByRole("status").filter({ hasText: "Reservation released." })
    .waitFor({ state: "attached" });
  await dutchOvenRow.getByText("Reserved by you", { exact: true }).waitFor({ state: "detached" });
  if ((await myReservedStat.locator(".stat-value").textContent())?.trim() !== "0") {
    throw new Error("The shopper's reserved count did not update after releasing.");
  }
  if (!(await giftCoordination.getByRole("button", { name: "Reserve this item" })
    .evaluate(element => element === document.activeElement))) {
    throw new Error("Releasing a reservation did not focus the available reservation action.");
  }

  const commentText = `Verification comment ${Date.now()}`;
  await giftCoordination.getByLabel("Add a comment").fill(commentText);
  await giftCoordination.getByRole("button", { name: "Add comment" }).click();
  await giftCoordination.getByRole("status").filter({ hasText: "Comment added." })
    .waitFor({ state: "attached" });
  const addedComment = giftCoordination.locator(".comment-item").filter({ hasText: commentText });
  const deleteComment = addedComment.getByRole("button", { name: "Delete comment by TaylorDemo" });
  await deleteComment.click();
  const commentDialog = giftCoordination.getByRole("alertdialog", { name: "Delete this comment?" });
  if (!(await commentDialog.getByRole("button", { name: "Keep comment" })
    .evaluate(element => element === document.activeElement))) {
    throw new Error("Comment deletion did not focus its safe action.");
  }
  await screenshot(page, "comment-delete-confirmation.png");
  await page.setViewportSize({ width: 390, height: 844 });
  await assertMinimumTouchTarget(
    commentDialog.getByRole("button", { name: "Keep comment" }),
    "Mobile keep-comment action"
  );
  await assertMinimumTouchTarget(
    commentDialog.getByRole("button", { name: "Delete comment", exact: true }),
    "Mobile delete-comment action"
  );
  await screenshot(page, "comment-delete-confirmation-mobile.png");
  await page.setViewportSize({ width: 1280, height: 900 });
  await commentDialog.getByRole("button", { name: "Keep comment" }).click();
  await commentDialog.waitFor({ state: "detached" });
  if (!(await deleteComment.evaluate(element => element === document.activeElement))) {
    throw new Error("Keeping a comment did not restore focus to its deletion trigger.");
  }
  await deleteComment.click();
  await giftCoordination.getByRole("button", { name: "Delete comment", exact: true }).click();
  await giftCoordination.getByRole("status").filter({ hasText: "Comment deleted." })
    .waitFor({ state: "attached" });
  if (!(await giftCoordination.getByLabel("Add a comment")
    .evaluate(element => element === document.activeElement))) {
    throw new Error("Deleting a comment did not focus the surviving comment composer.");
  }

  if (diagnostics.browserErrors.length > 0) {
    throw new Error(`Guest browser errors: ${diagnostics.browserErrors.join(" | ")}`);
  }
  if (diagnostics.failedResponses.length > 0) {
    throw new Error(`Guest failed responses: ${diagnostics.failedResponses.join(" | ")}`);
  }

  results.push({
    scenario: "guest-collaboration",
    loginStatus,
    seedAuthorizationStatus: forbiddenSeed.status(),
    deleteAuthorizationStatus: forbiddenDelete.status(),
    visitedRoutes,
    assertions: [
      "invitation acceptance retries reconcile an already committed decision",
      "combined availability filters retain all items",
      "grid gift coordination opens the matching list row",
      "items made private by collaborators disappear immediately for their creator",
      "private collaborator items remain visible to the wishlist owner",
      "private item persistence and viewer-filtered lookup endpoints return success",
      "Cancel reservation has at least 4.5:1 hover contrast in both themes"
    ]
  });
  await context.close();
}

async function verifyFriendJourney(browser, manifest, results) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  const diagnostics = monitorPage(page);
  const visitedRoutes = [];
  const loginStatus = await login(context, "friend", friendEmail);

  const activityResponse = await context.request.get(`${baseUrl}/api/activities/friends`);
  if (!activityResponse.ok()) {
    throw new Error(`Friend activity request returned ${activityResponse.status()}.`);
  }
  const activities = await activityResponse.json();
  if (!activities.some(activity => activity.publicId === "demo-wishlist-activity")) {
    throw new Error("Visible friend wishlist activity was omitted.");
  }
  if (activities.some(activity => activity.publicId === "demo-private-wishlist-activity")) {
    throw new Error("Private wishlist activity was disclosed to a friend.");
  }

  await visit(page, "/events", "Holiday Gift Exchange", visitedRoutes);
  if (await page.getByRole("button", { name: "Actions for Holiday Gift Exchange" }).count() !== 0) {
    throw new Error("A non-owner received an event actions menu.");
  }

  for (const route of [
    `/api/events/${manifest.eventPublicId}`,
    `/api/events/${manifest.eventPublicId}/wishlists`
  ]) {
    const response = await context.request.get(`${baseUrl}${route}`);
    if (!response.ok()) {
      throw new Error(`Friend event data request to ${route} returned ${response.status()}.`);
    }

    const payload = await response.json();
    const wishlists = Array.isArray(payload) ? payload : payload.eventWishlists;
    if ((wishlists ?? []).some(wishlist => wishlist.owner?.email)) {
      throw new Error(`Event wishlist owner email was disclosed by ${route}.`);
    }
  }

  await visit(page, `/events/${manifest.eventPublicId}`, "Holiday Gift Exchange", visitedRoutes);
  const friendMatch = page.locator(".gift-match");
  await friendMatch.getByRole("heading", { name: "AlexDemo" }).waitFor({ state: "visible" });
  await friendMatch.getByRole("link", { name: /Shop within .* budget/ }).waitFor({ state: "visible" });
  await friendMatch.getByText("Your match stays private.").waitFor({ state: "visible" });
  await page.getByRole("link", { name: "My reservations", exact: true }).click();
  await assertVisible(page, "My reserved items");
  await assertVisible(page, "Noise-Cancelling Headphones");
  const countdown = (await friendMatch.getByTestId("exchange-countdown").textContent())?.trim() ?? "";
  if (!/^(today|tomorrow|in \d+ days)$/i.test(countdown)) {
    throw new Error(`The match did not show how soon the exchange is: ${countdown}`);
  }
  const reservedSpend = (await page.getByTestId("reserved-spend").textContent())?.replace(/\s+/g, " ").trim() ?? "";
  if (!/\$[\d,.]+ reserved/.test(reservedSpend) || !/budget/.test(reservedSpend)) {
    throw new Error(`The reserved items did not total against the exchange budget: ${reservedSpend}`);
  }
  const reservedLinkTargets = await page.locator(".event-reserved-items a[href^='/wishlists/']")
    .evaluateAll(links => links.map(link => link.target));
  if (reservedLinkTargets.length === 0 || reservedLinkTargets.some(target => target === "_blank")) {
    throw new Error("Reserved item wishlist links should open in the same tab.");
  }
  await page.getByRole("link", { name: "My match", exact: true }).click();
  await friendMatch.getByRole("heading", { name: "AlexDemo" }).waitFor({ state: "visible" });

  const inviteResponse = await context.request.post(
    `${baseUrl}/api/friends/invite?email=${encodeURIComponent(`  ${guestEmail.toUpperCase()}  `)}`
  );
  if (!inviteResponse.ok()) {
    throw new Error(`Existing-user email invitation returned ${inviteResponse.status()}.`);
  }
  const sentRequestsResponse = await context.request.get(`${baseUrl}/api/friends/requests/sent`);
  if (!sentRequestsResponse.ok()) {
    throw new Error(`Sent friend requests returned ${sentRequestsResponse.status()}.`);
  }
  const sentRequests = await sentRequestsResponse.json();
  if (!sentRequests.some(request => request.receiver?.email?.toLowerCase() === guestEmail ||
    request.receiver?.userName === "TaylorDemo")) {
    throw new Error("Case-insensitive existing-user invitation did not create a friend request.");
  }

  if (diagnostics.browserErrors.length > 0) {
    throw new Error(`Friend browser errors: ${diagnostics.browserErrors.join(" | ")}`);
  }
  if (diagnostics.failedResponses.length > 0) {
    throw new Error(`Friend failed responses: ${diagnostics.failedResponses.join(" | ")}`);
  }

  results.push({
    scenario: "friend-gift-exchange",
    loginStatus,
    visitedRoutes,
    assertions: ["case-insensitive, whitespace-trimmed existing-user invitation creates a sent friend request"]
  });
  await context.close();
}

async function assertNoHorizontalScroll(page, description) {
  if (await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth)) {
    throw new Error(`The ${description} page has horizontal overflow.`);
  }
}

async function verifyFeatureDayJourney(browser, manifest, results) {
  const assertions = [];
  const pastEventId = "demo-summer-cookout-swap";

  // C4: a brand-new account sees a dismissible checklist that stays dismissed.
  {
    const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const page = await context.newPage();
    const diagnostics = monitorPage(page);
    await login(context, "friend2", "playwright-friend2@openwish.local");
    const checklistApi = await context.request.get(`${baseUrl}/api/dashboard/checklist`);
    if (!checklistApi.ok()) {
      throw new Error(`Checklist API returned ${checklistApi.status()}.`);
    }
    const checklist = await checklistApi.json();
    if (checklist.isDismissed || checklist.hasWishlist) {
      throw new Error(`Unexpected new-account checklist: ${JSON.stringify(checklist)}`);
    }
    await page.goto(`${baseUrl}/`, { waitUntil: "domcontentloaded" });
    const panel = page.getByTestId("first-run-checklist");
    await panel.waitFor({ state: "visible" });
    if (await panel.locator("[data-step]").count() !== 4) {
      throw new Error("The checklist did not render its four steps.");
    }
    await screenshot(page, "first-run-checklist.png");
    const friendStep = checklist.steps.find(step => step.key === "friend");
    if (!friendStep) {
      throw new Error("The first-run checklist did not include a friend invitation step.");
    }
    await page.goto(new URL(friendStep.href, baseUrl).href, { waitUntil: "domcontentloaded" });
    await page.getByLabel("Email addresses").waitFor({ state: "visible" });
    await page.getByRole("navigation", { name: "Friends sections" })
      .locator('[aria-current="page"]').filter({ hasText: "Invite friends" }).waitFor();
    await page.goto(`${baseUrl}/`, { waitUntil: "domcontentloaded" });
    await panel.waitFor({ state: "visible" });
    await panel.getByRole("button", { name: "Dismiss the get started checklist" }).click();
    await panel.waitFor({ state: "detached" });
    await page.reload({ waitUntil: "domcontentloaded" });
    await page.locator("main").first().waitFor({ state: "visible" });
    await page.waitForTimeout(1500);
    if (await page.getByTestId("first-run-checklist").count() !== 0) {
      throw new Error("A dismissed checklist came back after reload.");
    }
    const after = await (await context.request.get(`${baseUrl}/api/dashboard/checklist`)).json();
    if (!after.isDismissed) {
      throw new Error("Checklist dismissal was not persisted.");
    }
    if (diagnostics.browserErrors.length > 0 || diagnostics.failedResponses.length > 0) {
      throw new Error(`Checklist diagnostics: ${[...diagnostics.browserErrors, ...diagnostics.failedResponses].join(" | ")}`);
    }
    assertions.push("new-account checklist links to friend invitations, dismisses, and stays dismissed");
    await context.close();
  }

  // C3: a co-participant who is not a friend is suggested and can be asked.
  {
    const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const page = await context.newPage();
    const diagnostics = monitorPage(page);
    await login(context, "friend", friendEmail);
    const suggestionsApi = await context.request.get(`${baseUrl}/api/friends/suggestions`);
    if (!suggestionsApi.ok()) {
      throw new Error(`Suggestions API returned ${suggestionsApi.status()}.`);
    }
    const suggestions = await suggestionsApi.json();
    if (JSON.stringify(suggestions).includes("@")) {
      throw new Error("Friend suggestions disclosed an email address.");
    }
    if (suggestions.some(suggestion => suggestion.userName === "AlexDemo")) {
      throw new Error("An existing friend was suggested.");
    }
    const casey = suggestions.find(suggestion => suggestion.userName === "CaseyDemo");
    if (!casey) {
      throw new Error(`CaseyDemo was not suggested: ${JSON.stringify(suggestions)}`);
    }
    await page.goto(`${baseUrl}/friends?section=invite`, { waitUntil: "domcontentloaded" });
    const panel = page.getByTestId("friend-suggestions");
    await panel.waitFor({ state: "visible" });
    await panel.getByText("CaseyDemo").waitFor({ state: "visible" });
    await screenshot(page, "friend-suggestions.png");
    await panel.getByRole("button", { name: "Send friend request to CaseyDemo" }).click();
    await panel.getByText("Friend request sent to CaseyDemo. Follow it under Sent requests.").waitFor({ state: "visible" });
    if (await panel.getByRole("button", { name: "Send friend request to CaseyDemo" }).count() !== 0) {
      throw new Error("A suggestion stayed actionable after its request was sent.");
    }
    const sent = await (await context.request.get(`${baseUrl}/api/friends/requests/sent`)).json();
    if (!sent.some(request => request.receiver?.userName === "CaseyDemo")) {
      throw new Error("Suggesting a friend did not create a friend request.");
    }
    if (diagnostics.browserErrors.length > 0 || diagnostics.failedResponses.length > 0) {
      throw new Error(`Suggestion diagnostics: ${[...diagnostics.browserErrors, ...diagnostics.failedResponses].join(" | ")}`);
    }
    assertions.push("friend suggestions list co-participants without emails and send a real request");
    await context.close();
  }

  // D4: only the organizer can reveal; members then see names, outsiders never do.
  {
    const ownerContext = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const friendContext = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true });
    const guestContext = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const ownerPage = await ownerContext.newPage();
    const friendPage = await friendContext.newPage();
    const ownerDiagnostics = monitorPage(ownerPage);
    const friendDiagnostics = monitorPage(friendPage);
    await login(ownerContext, "owner", ownerEmail);
    await login(friendContext, "friend", friendEmail);
    await login(guestContext, "guest", guestEmail);

    const friendBefore = await friendContext.request.get(`${baseUrl}/api/events/${pastEventId}/revealed-pairings`);
    if (!friendBefore.ok() || (await friendBefore.json()).length !== 0) {
      throw new Error("Pairings were visible before the organizer revealed them.");
    }
    const friendReveal = await friendContext.request.post(`${baseUrl}/api/events/${pastEventId}/reveal-gift-exchange`);
    if (friendReveal.status() !== 403) {
      throw new Error("A participant revealed the exchange.");
    }
    const guestPairings = await guestContext.request.get(`${baseUrl}/api/events/${pastEventId}/revealed-pairings`);
    if (guestPairings.status() !== 403) {
      throw new Error("A non-member could request revealed pairings.");
    }

    await friendPage.goto(`${baseUrl}/events/${pastEventId}`, { waitUntil: "domcontentloaded" });
    await assertVisible(friendPage, "Summer Cookout Swap");
    if (await friendPage.getByTestId("exchange-reveal").count() !== 0) {
      throw new Error("A participant saw the organizer reveal panel before the reveal.");
    }

    await ownerPage.goto(`${baseUrl}/events/${pastEventId}`, { waitUntil: "domcontentloaded" });
    const reveal = ownerPage.getByTestId("exchange-reveal");
    await reveal.waitFor({ state: "visible" });
    await screenshot(ownerPage, "exchange-reveal-ready.png");
    await reveal.getByRole("button", { name: "Reveal assignments" }).click();
    await reveal.getByRole("button", { name: "Reveal to everyone" }).click();
    await reveal.getByText("AlexDemo").first().waitFor({ state: "visible" });
    await reveal.getByText("JordanDemo").first().waitFor({ state: "visible" });
    if ((await reveal.textContent()).includes("@")) {
      throw new Error("The revealed pairings disclosed an email address.");
    }
    await screenshot(ownerPage, "exchange-revealed.png", false, true, '[data-testid="exchange-reveal"]');

    await friendPage.reload({ waitUntil: "domcontentloaded" });
    const friendReveal2 = friendPage.getByTestId("exchange-reveal");
    await friendReveal2.waitFor({ state: "visible" });
    await friendReveal2.getByText("JordanDemo").first().waitFor({ state: "visible" });
    if (await friendReveal2.getByRole("button", { name: "Reveal assignments" }).count() !== 0) {
      throw new Error("A participant was offered the reveal button.");
    }
    await screenshot(friendPage, "exchange-revealed-mobile.png", false, true, '[data-testid="exchange-reveal"]');

    const guestAfter = await guestContext.request.get(`${baseUrl}/api/events/${pastEventId}/revealed-pairings`);
    if (guestAfter.status() !== 403) {
      throw new Error("A non-member could see pairings after the reveal.");
    }
    const raced = await Promise.all([
      ownerContext.request.post(`${baseUrl}/api/events/${pastEventId}/reveal-gift-exchange`),
      ownerContext.request.post(`${baseUrl}/api/events/${pastEventId}/reset-gift-exchange`),
      ownerContext.request.post(`${baseUrl}/api/events/${pastEventId}/reveal-gift-exchange`)
    ]);
    if (raced[0].status() !== 200 || raced[2].status() !== 200 || raced[1].ok()) {
      throw new Error(`Concurrent reveal/reset returned ${raced.map(r => r.status()).join(",")}.`);
    }
    const racedPairings = await (await friendContext.request.get(`${baseUrl}/api/events/${pastEventId}/revealed-pairings`)).json();
    if (racedPairings.length !== 2) {
      throw new Error("Concurrent reveal and reset lost the revealed pairings.");
    }
    const resetAfter = await ownerContext.request.post(`${baseUrl}/api/events/${pastEventId}/reset-gift-exchange`);
    if (resetAfter.ok()) {
      throw new Error("A revealed exchange could still be reset.");
    }
    for (const diagnostics of [ownerDiagnostics, friendDiagnostics]) {
      if (diagnostics.browserErrors.length > 0 || diagnostics.failedResponses.length > 0) {
        throw new Error(`Reveal diagnostics: ${[...diagnostics.browserErrors, ...diagnostics.failedResponses].join(" | ")}`);
      }
    }
    assertions.push("exchange reveal is organizer-only, member-visible, hidden from outsiders, and locks reset");
    await ownerContext.close();
    await friendContext.close();
    await guestContext.close();
  }

  // B5-lite and J4: stale ideas are owner-only; grid coordination stays in grid view.
  {
    const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const page = await context.newPage();
    const diagnostics = monitorPage(page);
    await login(context, "owner", ownerEmail);
    const privateRoute = `/wishlists/${manifest.privateWishlistPublicId}`;
    await page.goto(`${baseUrl}${privateRoute}`, { waitUntil: "domcontentloaded" });
    const stale = page.getByTestId("stale-ideas");
    await stale.waitFor({ state: "visible" });
    await stale.getByText("A quiet weekend away").waitFor({ state: "visible" });
    await screenshot(page, "stale-ideas.png");

    const strangerContext = await browser.newContext();
    await login(strangerContext, "guest", guestEmail);
    const forbidden = await strangerContext.request.post(
      `${baseUrl}/api/wishlists/${manifest.privateWishlistPublicId}/items/demo-private-item/still-wanted`);
    if (forbidden.status() !== 403) {
      throw new Error("A non-owner confirmed an idea.");
    }
    await strangerContext.close();

    // B5: archive instead of delete; archived ideas leave every shopper's view and the owner can restore them.
    const archivedForbidden = await (async () => {
      const outsider = await browser.newContext();
      await login(outsider, "guest", guestEmail);
      const response = await outsider.request.put(
        `${baseUrl}/api/wishlists/${manifest.privateWishlistPublicId}/items/demo-private-item/archived`,
        { data: { isArchived: true } });
      await outsider.close();
      return response.status();
    })();
    if (archivedForbidden !== 403) {
      throw new Error(`A non-owner archived an idea (${archivedForbidden}).`);
    }
    await stale.getByRole("button", { name: "Archive A quiet weekend away" }).click();
    await stale.waitFor({ state: "detached" });
    const archivedSection = page.getByTestId("archived-section");
    await archivedSection.waitFor({ state: "visible" });
    await archivedSection.locator("summary").click();
    await archivedSection.getByText("A quiet weekend away").waitFor({ state: "visible" });
    await screenshot(page, "archived-ideas.png");
    const archivedApi = await (await context.request.get(`${baseUrl}/api/wishlists/${manifest.privateWishlistPublicId}`)).json();
    if (!archivedApi.archivedItems?.some(item => item.name === "A quiet weekend away") ||
        archivedApi.items.some(item => item.name === "A quiet weekend away")) {
      throw new Error("Archiving did not move the idea out of the active list.");
    }
    await archivedSection.getByTestId("restore-archived-idea").click();
    await archivedSection.waitFor({ state: "detached" });
    // Restoring counts as touching the idea, so it is active again and no longer stale.
    await stale.waitFor({ state: "detached" });
    const keepResponse = await context.request.post(
      `${baseUrl}/api/wishlists/${manifest.privateWishlistPublicId}/items/demo-private-item/still-wanted`);
    if (!keepResponse.ok()) {
      throw new Error(`Confirming a restored idea returned ${keepResponse.status()}.`);
    }
    await page.reload({ waitUntil: "domcontentloaded" });
    await assertVisible(page, "A quiet weekend away");
    if (await page.getByTestId("stale-ideas").count() !== 0) {
      throw new Error("A confirmed idea was flagged as stale again.");
    }

    await page.goto(`${baseUrl}/wishlists/${manifest.wishlistPublicId}`, { waitUntil: "domcontentloaded" });
    if (await page.getByTestId("stale-ideas").count() !== 0) {
      throw new Error("Fresh ideas were flagged as stale.");
    }
    await page.close();
    await context.close();
    assertions.push("owner confirms a stale idea; non-owners are refused");
  }

  // B3: owners move, copy, and bulk edit ideas; non-owners are refused.
  {
    const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const page = await context.newPage();
    const diagnostics = monitorPage(page);
    await login(context, "owner", ownerEmail);
    const mainId = manifest.wishlistPublicId;
    const otherId = manifest.privateWishlistPublicId;
    const parkPassCount = async (id) => {
      const response = await context.request.get(`${baseUrl}/api/wishlists/${id}/items`);
      if (!response.ok()) {
        throw new Error(`Items request for ${id} failed with ${response.status()}.`);
      }
      return (await response.json()).filter((item) => item.name === "National Park Pass");
    };
    const organize = async (listId, selectLast) => {
      // Prerendered controls are visible before Blazor attaches their event handlers.
      await page.goto(`${baseUrl}/wishlists/${listId}`, { waitUntil: "networkidle" });
      await page.locator("#organize-toggle").click();
      await page.locator("#organize-body").waitFor({ state: "visible" });
      const boxes = page.locator(".organize-list li", { hasText: "National Park Pass" }).getByRole("checkbox");
      await (selectLast ? boxes.last() : boxes.first()).check();
    };
    const notice = (text) => page.getByRole("alert").filter({ hasText: text }).waitFor({ state: "visible" });
    const otherName = await page.goto(`${baseUrl}/wishlists/${otherId}`, { waitUntil: "domcontentloaded" })
      .then(() => page.locator("h1").first().innerText());

    // Copy to another list.
    await organize(mainId, false);
    await page.locator("#organize-target").selectOption(otherId);
    await screenshot(page, "organize-ideas.png");
    await page.locator("#organize-copy").click();
    await notice(`Copied 1 idea to ${otherName}.`);
    if ((await parkPassCount(mainId)).length !== 1 || (await parkPassCount(otherId)).length !== 1) {
      throw new Error("Copying left the wrong number of National Park Pass ideas.");
    }

    // Set priority and most wanted on the copy.
    await organize(otherId, false);
    await page.locator("#organize-priority").selectOption("1");
    await page.locator("#organize-set-priority").click();
    await notice("Set 1 idea to high priority.");
    await organize(otherId, false);
    await page.locator("#organize-pin").click();
    await notice("Marked 1 idea as most wanted.");
    const [copy] = await parkPassCount(otherId);
    if (copy.priority !== 1 || copy.isPinned !== true) {
      throw new Error("Bulk priority and most wanted were not saved.");
    }

    // Move the copy back to the main list.
    await organize(otherId, false);
    await page.locator("#organize-target").selectOption(mainId);
    await page.locator("#organize-move").click();
    await notice("Moved 1 idea to");
    if ((await parkPassCount(mainId)).length !== 2 || (await parkPassCount(otherId)).length !== 0) {
      throw new Error("Moving did not transfer the idea.");
    }

    // Remove the extra copy after confirmation.
    await organize(mainId, true);
    await page.locator("#organize-remove").click();
    await screenshot(page, "organize-remove-confirm.png");
    await page.locator("#organize-remove-confirm").click();
    await notice("Removed 1 idea.");
    if ((await parkPassCount(mainId)).length !== 1) {
      throw new Error("Bulk removal did not remove exactly one idea.");
    }

    await page.setViewportSize({ width: 390, height: 844 });
    await organize(mainId, false);
    await screenshot(page, "organize-ideas-mobile.png");

    const friendContext = await browser.newContext();
    await login(friendContext, "friend", friendEmail);
    const [parkPass] = await parkPassCount(mainId);
    const transferResponse = await friendContext.request.post(`${baseUrl}/api/wishlists/${mainId}/items/transfer`, {
      data: { itemPublicIds: [parkPass.publicId], targetWishlistPublicId: otherId, copy: false }
    });
    const bulkResponse = await friendContext.request.post(`${baseUrl}/api/wishlists/${mainId}/items/bulk`, {
      data: { itemPublicIds: [parkPass.publicId], action: "Remove" }
    });
    if (transferResponse.status() !== 403 || bulkResponse.status() !== 403) {
      throw new Error(`Non-owner organize calls returned ${transferResponse.status()} and ${bulkResponse.status()}.`);
    }
    await page.goto(`${baseUrl}/wishlists/${mainId}`, { waitUntil: "domcontentloaded" });
    const friendPage = await friendContext.newPage();
    await friendPage.goto(`${baseUrl}/wishlists/${mainId}`, { waitUntil: "domcontentloaded" });
    await assertVisible(friendPage, "Noise-Cancelling Headphones");
    if (await friendPage.locator("#organize-toggle").count() !== 0) {
      throw new Error("A non-owner saw the organize controls.");
    }
    await friendContext.close();

    if (diagnostics.browserErrors.length > 0 || diagnostics.failedResponses.length > 0) {
      throw new Error(`Organize diagnostics: ${[...diagnostics.browserErrors, ...diagnostics.failedResponses].join(" | ")}`);
    }
    await page.close();
    await context.close();
    assertions.push("owner copies, moves, prioritizes, and removes ideas in bulk; non-owners are refused");
  }

  {
    const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const page = await context.newPage();
    const diagnostics = monitorPage(page);
    await login(context, "friend", friendEmail);
    let releaseActivation;
    const activation = new Promise(resolve => { releaseActivation = resolve; });
    await page.route("**/_framework/blazor.web.js", async route => {
      await activation;
      await route.continue();
    });
    const gridView = page.getByRole("button", { name: "Grid view" });
    const listView = page.getByRole("button", { name: "List view" });
    try {
      await page.goto(`${baseUrl}/wishlists/${manifest.wishlistPublicId}`, { waitUntil: "commit" });
      await assertVisible(page, "Noise-Cancelling Headphones");
      if (!await gridView.isDisabled() || !await listView.isDisabled()) {
        throw new Error("Wishlist view toggles accepted input before interactive activation.");
      }
    } finally {
      releaseActivation();
    }
    await gridView.click();
    await page.locator(".wishlist-content.grid-view").waitFor({ state: "visible" });
    const toggle = page.locator(".wishlist-content.grid-view button[aria-controls^='item-coordination-']").first();
    await toggle.click();
    await page.locator(".item-coordination").first().waitFor({ state: "visible" });
    if (await page.locator(".wishlist-content.list-view").count() !== 0) {
      throw new Error("Grid coordination switched the page back to list view.");
    }
    if (await toggle.getAttribute("aria-expanded") !== "true") {
      throw new Error("The grid coordination toggle did not report expanded.");
    }
    await screenshot(page, "grid-inline-coordination.png");
    await toggle.click();
    await page.locator(".item-coordination").first().waitFor({ state: "detached" });
    if (diagnostics.browserErrors.length > 0 || diagnostics.failedResponses.length > 0) {
      throw new Error(`Grid diagnostics: ${[...diagnostics.browserErrors, ...diagnostics.failedResponses].join(" | ")}`);
    }
    assertions.push("wishlist view toggles wait for activation; grid cards coordinate gifts inline without leaving grid view");
    await context.close();
  }

  // A1: a shopper sees only their own reservations, grouped by recipient.
  {
    const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
    const page = await context.newPage();
    const diagnostics = monitorPage(page);
    await login(context, "friend", friendEmail);
    const planApi = await context.request.get(`${baseUrl}/api/gift-plan`);
    if (!planApi.ok()) {
      throw new Error(`Gift plan API returned ${planApi.status()}.`);
    }
    const plan = await planApi.json();
    const alexGroup = plan.recipients.find(recipient => recipient.recipientName === "AlexDemo");
    if (!alexGroup || !alexGroup.items.some(item => item.itemName === "Noise-Cancelling Headphones")) {
      throw new Error(`The gift plan is missing the reserved headphones: ${JSON.stringify(plan)}`);
    }
    if (JSON.stringify(plan).includes("@")) {
      throw new Error("The gift plan disclosed an email address.");
    }
    await page.goto(`${baseUrl}/`, { waitUntil: "domcontentloaded" });
    const toBuyAttention = page.getByTestId("attention-gifts-to-buy");
    await toBuyAttention.waitFor({ state: "visible" });
    await toBuyAttention.getByText("1 gift on your gift plan").waitFor({ state: "visible" });
    await screenshot(page, "dashboard-gifts-to-buy.png");
    await toBuyAttention.click();
    await page.waitForURL(/\/gift-plan$/);
    const planPage = page.getByTestId("gift-plan");
    await planPage.getByRole("heading", { name: "AlexDemo" }).waitFor({ state: "visible" });
    await planPage.getByTestId("gift-plan-item").filter({ hasText: "Noise-Cancelling Headphones" }).waitFor({ state: "visible" });
    await planPage.getByTestId("gift-plan-total").filter({ hasText: "249.99" }).waitFor({ state: "visible" });
    const occasionDate = alexGroup.items.find(item => item.itemName === "Noise-Cancelling Headphones").eventDate;
    if (!occasionDate) {
      throw new Error("The reserved gift lost its occasion date.");
    }
    // A verification run can cross UTC midnight after the fixture was seeded.
    const daysUntilOccasion = Math.floor(Date.parse(occasionDate) / 86400000) - Math.floor(Date.now() / 86400000);
    await planPage.getByTestId("gift-plan-occasion").filter({ hasText: `In ${daysUntilOccasion} days` }).waitFor({ state: "visible" });
    await planPage.getByTestId("gift-plan-over-budget").filter({ hasText: "Over the $75.00 budget for Holiday Gift Exchange" }).waitFor({ state: "visible" });
    await screenshot(page, "gift-plan.png");
    const headphonesRow = planPage.getByTestId("gift-plan-item").filter({ hasText: "Noise-Cancelling Headphones" });
    await headphonesRow.getByRole("button", { name: /Mark as bought/ }).click();
    await headphonesRow.getByTestId("gift-plan-bought").waitFor({ state: "visible" });
    await planPage.getByTestId("gift-plan-to-buy").filter({ hasText: "0" }).waitFor({ state: "visible" });
    const afterBuy = await (await context.request.get(`${baseUrl}/api/gift-plan`)).json();
    if (!afterBuy.recipients.flatMap(recipient => recipient.items).some(item => item.itemName === "Noise-Cancelling Headphones" && item.purchasedOn)) {
      throw new Error("Marking a gift as bought was not saved.");
    }
    await headphonesRow.getByRole("button", { name: /Mark as wrapped/ }).click();
    await headphonesRow.getByTestId("gift-plan-wrapped").waitFor({ state: "visible" });
    await planPage.getByTestId("gift-plan-wrap-summary").filter({ hasText: "1 bought, 1 wrapped" }).waitFor({ state: "visible" });
    const afterWrap = await (await context.request.get(`${baseUrl}/api/gift-plan`)).json();
    if (!afterWrap.recipients.flatMap(recipient => recipient.items).some(item => item.itemName === "Noise-Cancelling Headphones" && item.wrappedOn)) {
      throw new Error("Marking a gift as wrapped was not saved.");
    }
    await screenshot(page, "gift-plan-bought.png");
    const notReserver = await browser.newContext();
    await login(notReserver, "owner", ownerEmail);
    const forbiddenWrap = await notReserver.request.put(
      `${baseUrl}/api/gift-plan/demo-family-gift-ideas/items/demo-noise-cancelling-headphones/wrapped`,
      { data: { isWrapped: false } });
    if (forbiddenWrap.status() !== 404) {
      throw new Error(`A non-reserver changed a gift's wrapped status (${forbiddenWrap.status()}).`);
    }
    const forbiddenToggle = await notReserver.request.put(
      `${baseUrl}/api/gift-plan/demo-family-gift-ideas/items/demo-noise-cancelling-headphones/purchased`,
      { data: { isPurchased: true } });
    if (forbiddenToggle.status() !== 404) {
      throw new Error(`A non-reserver changed a gift's bought status (${forbiddenToggle.status()}).`);
    }
    await notReserver.close();
    await headphonesRow.getByRole("button", { name: /Not bought yet/ }).click();
    await headphonesRow.getByRole("button", { name: /Mark as bought/ }).waitFor({ state: "visible" });
    // Filter, shopping list, and release.
    await planPage.getByTestId("gift-plan-show-to-buy").click();
    await planPage.getByTestId("gift-plan-item").filter({ hasText: "Noise-Cancelling Headphones" }).waitFor({ state: "visible" });
    await headphonesRow.getByRole("button", { name: /Mark as bought/ }).click();
    await planPage.getByTestId("gift-plan-all-bought").waitFor({ state: "visible" });
    if (await planPage.getByTestId("gift-plan-item").count() !== 0) {
      throw new Error("The still-to-buy filter kept showing a bought gift.");
    }
    await planPage.getByTestId("gift-plan-copy").isDisabled().then(disabled => {
      if (!disabled) {
        throw new Error("Copy shopping list stayed enabled with nothing left to buy.");
      }
    });
    await planPage.getByTestId("gift-plan-show-all").click();
    await headphonesRow.getByRole("button", { name: /Not bought yet/ }).click();
    await headphonesRow.getByRole("button", { name: /Mark as bought/ }).waitFor({ state: "visible" });
    await context.grantPermissions(["clipboard-read", "clipboard-write"], { origin: new URL(baseUrl).origin }).catch(() => {});
    // Plain-HTTP test hosts have no async clipboard, so also observe what the real copy command selects.
    await page.evaluate(() => {
      window.__copyCommandText = null;
      document.addEventListener("copy", () => {
        const field = document.activeElement;
        window.__copyCommandText = field && "value" in field ? field.value.substring(field.selectionStart, field.selectionEnd) : null;
      }, { once: true });
    });
    await planPage.getByTestId("gift-plan-copy").click();
    await planPage.getByTestId("gift-plan-copy").getByText("List copied").waitFor({ state: "visible" });
    // The real browser clipboard (or its plain-HTTP fallback) must hold the list, not a stub.
    const copiedPlan = await page.evaluate(async () => {
      try {
        return await navigator.clipboard.readText();
      } catch {
        return window.__copyCommandText;
      }
    });
    if (!copiedPlan?.includes("AlexDemo") || !copiedPlan.includes("Noise-Cancelling Headphones") || !copiedPlan.includes("$249.99")) {
      throw new Error(`The copied shopping list is wrong: ${copiedPlan}`);
    }
    await screenshot(page, "gift-plan-toolbar.png");

    // Over-budget filter, search, per-person progress and copy, and print.
    await planPage.getByTestId("gift-plan-show-over-budget").click();
    await planPage.getByTestId("gift-plan-item").filter({ hasText: "Noise-Cancelling Headphones" }).waitFor({ state: "visible" });
    for (const row of await planPage.getByTestId("gift-plan-item").all()) {
      await row.getByTestId("gift-plan-over-budget").waitFor({ state: "visible" });
    }
    await planPage.getByTestId("gift-plan-show-all").click();
    const searchBox = planPage.getByTestId("gift-plan-search");
    await searchBox.fill("zzz-no-such-gift");
    await planPage.getByTestId("gift-plan-no-match").waitFor({ state: "visible" });
    if (await planPage.getByTestId("gift-plan-item").count() !== 0) {
      throw new Error("Searching the gift plan for a missing gift still listed gifts.");
    }
    await searchBox.press("Escape");
    await planPage.getByTestId("gift-plan-item").filter({ hasText: "Noise-Cancelling Headphones" }).waitFor({ state: "visible" });
    await searchBox.fill("headphones");
    await planPage.getByTestId("gift-plan-item").filter({ hasText: "Noise-Cancelling Headphones" }).waitFor({ state: "visible" });
    await planPage.getByTestId("gift-plan-progress").first().getByText(/\d+ of \d+ bought/).waitFor({ state: "visible" });
    await page.evaluate(() => {
      window.__copyCommandText = null;
      document.addEventListener("copy", () => {
        const field = document.activeElement;
        window.__copyCommandText = field && "value" in field ? field.value.substring(field.selectionStart, field.selectionEnd) : null;
      }, { once: true });
    });
    await planPage.getByTestId("gift-plan-copy-person").first().click();
    await planPage.getByTestId("gift-plan-copy-person").first().getByText("Copied").waitFor({ state: "visible" });
    const copiedPerson = await page.evaluate(async () => {
      try {
        return await navigator.clipboard.readText();
      } catch {
        return window.__copyCommandText;
      }
    });
    if (!copiedPerson?.startsWith("Gifts for ") || !copiedPerson.includes("Noise-Cancelling Headphones") || !copiedPerson.includes("$249.99")) {
      throw new Error(`The copied list for one person is wrong: ${copiedPerson}`);
    }
    await screenshot(page, "gift-plan-search.png");
    await searchBox.fill("");
    await page.evaluate(() => {
      window.__printCalls = 0;
      window.print = () => { window.__printCalls += 1; };
    });
    await planPage.getByTestId("gift-plan-print").click();
    await page.waitForFunction(() => window.__printCalls === 1);
    assertions.push("gift plan filters to over-budget gifts, searches by gift, person, list, or event, shows per-person progress, copies one person's list, and prints");

    await headphonesRow.getByTestId("gift-plan-release").click();
    await headphonesRow.getByTestId("gift-plan-release-confirm").waitFor({ state: "visible" });
    await screenshot(page, "gift-plan-release-confirm.png");
    await headphonesRow.getByRole("button", { name: "Keep" }).click();
    await headphonesRow.getByTestId("gift-plan-release").waitFor({ state: "visible" });

    // Release a throwaway reservation so the seeded one stays in place for later scenarios.
    const releaseOwner = await browser.newContext();
    await login(releaseOwner, "owner", ownerEmail);
    const created = await releaseOwner.request.post(`${baseUrl}/api/wishlists/demo-family-gift-ideas/items`, {
      data: { name: "Release check mug", price: 12 }
    });
    const tempItemId = Number(created.headers().location?.split("/").filter(Boolean).at(-1));
    if (!created.ok() || !Number.isInteger(tempItemId)) {
      throw new Error(`Creating the release-check idea returned ${created.status()}.`);
    }
    const tempReserve = await context.request.post(
      `${baseUrl}/api/wishlists/demo-family-gift-ideas/items/${tempItemId}/reserve`,
      { data: { isAnonymous: false } });
    if (!tempReserve.ok()) {
      throw new Error(`Reserving the release-check idea returned ${tempReserve.status()}.`);
    }
    await page.reload({ waitUntil: "domcontentloaded" });
    const mugRow = planPage.getByTestId("gift-plan-item").filter({ hasText: "Release check mug" });
    await mugRow.waitFor({ state: "visible" });
    const tempItems = await (await releaseOwner.request.get(`${baseUrl}/api/wishlists/demo-family-gift-ideas/items`)).json();
    const tempPublicId = tempItems.find(item => item.name === "Release check mug")?.publicId;
    const notReleaser = await browser.newContext();
    await login(notReleaser, "owner", ownerEmail);
    const forbiddenRelease = await notReleaser.request.delete(
      `${baseUrl}/api/gift-plan/demo-family-gift-ideas/items/${tempPublicId}`);
    if (forbiddenRelease.status() !== 404) {
      throw new Error(`A non-reserver released someone else's reservation (${forbiddenRelease.status()}).`);
    }
    await notReleaser.close();
    await mugRow.getByTestId("gift-plan-release").click();
    await mugRow.getByTestId("gift-plan-release-confirm").click();
    await mugRow.waitFor({ state: "detached" });
    const afterRelease = await (await context.request.get(`${baseUrl}/api/gift-plan`)).json();
    if (afterRelease.recipients.flatMap(recipient => recipient.items).some(item => item.itemName === "Release check mug")) {
      throw new Error("Releasing a gift did not remove it from the plan.");
    }
    await planPage.getByTestId("gift-plan-item").filter({ hasText: "Noise-Cancelling Headphones" }).waitFor({ state: "visible" });
    await releaseOwner.request.delete(`${baseUrl}/api/wishlists/demo-family-gift-ideas/items/${tempItemId}`);
    await releaseOwner.close();
    assertions.push("gift plan orders people by occasion, flags gifts over the event budget, filters to still-to-buy gifts, copies a shopping list, and releases a reservation only for its holder");
    await page.setViewportSize({ width: 390, height: 844 });
    await planPage.getByTestId("gift-plan-item").first().waitFor({ state: "visible" });
    await assertNoHorizontalScroll(page, "gift plan");
    await screenshot(page, "gift-plan-mobile.png");

    const ownerContext = await browser.newContext();
    await login(ownerContext, "owner", ownerEmail);
    const ownerPage = await ownerContext.newPage();
    await ownerPage.goto(`${baseUrl}/`, { waitUntil: "domcontentloaded" });
    await ownerPage.locator("main").first().waitFor({ state: "visible" });
    await ownerPage.waitForTimeout(1500);
    if (await ownerPage.getByTestId("attention-gifts-to-buy").count() !== 0) {
      throw new Error("The wishlist owner saw a gift reminder for someone else's reservation.");
    }
    const ownerPlan = await (await ownerContext.request.get(`${baseUrl}/api/gift-plan`)).json();
    if (ownerPlan.recipients.some(recipient => recipient.items.some(item => item.itemName === "Noise-Cancelling Headphones"))) {
      throw new Error("The wishlist owner could see a shopper's gift plan.");
    }
    const birthdayPanel = ownerPage.getByTestId("upcoming-birthdays");
    await birthdayPanel.waitFor({ state: "visible" });
    await birthdayPanel.getByTestId("upcoming-birthday").filter({ hasText: "JordanDemo" }).waitFor({ state: "visible" });
    if (await birthdayPanel.getByText("CaseyDemo").count() !== 0) {
      throw new Error("A birthday outside the 30-day window appeared on the dashboard.");
    }
    await screenshot(ownerPage, "dashboard-birthdays.png");
    // Birthday nudge: it appears only for a gift the viewer reserved and has not bought, and links to the plan.
    if (await birthdayPanel.getByTestId("birthday-gift-nudge").count() !== 0) {
      throw new Error("A birthday nudge appeared without a reserved gift.");
    }
    const calendarResponse = await ownerContext.request.get(`${baseUrl}/api/birthdays/calendar.ics`);
    const calendarText = await calendarResponse.text();
    if (!calendarResponse.ok() || !calendarResponse.headers()["content-type"]?.includes("text/calendar") ||
        !calendarText.includes("SUMMARY:JordanDemo's birthday") || !calendarText.includes("RRULE:FREQ=YEARLY") ||
        !calendarText.includes("SUMMARY:CaseyDemo's birthday") || calendarText.includes("playwright-") ||
        /BDAY|DTSTART;VALUE=DATE:\d{4}0000/.test(calendarText)) {
      throw new Error("The friends' birthday calendar was missing, unscoped, or leaked private details.");
    }
    const anonymousCalendar = await browser.newContext();
    const anonymousStatus = (await anonymousCalendar.request.get(`${baseUrl}/api/birthdays/calendar.ics`, { maxRedirects: 0 })).status();
    await anonymousCalendar.close();
    if (anonymousStatus === 200) {
      throw new Error("An anonymous visitor downloaded the birthday calendar.");
    }
    const downloadPromise = ownerPage.waitForEvent("download");
    await birthdayPanel.getByTestId("birthday-calendar-download").click();
    if ((await downloadPromise).suggestedFilename() !== "openwish-birthdays.ics") {
      throw new Error("The birthday calendar download had an unexpected file name.");
    }
    await ownerPage.setViewportSize({ width: 1280, height: 900 });
    await ownerPage.goto(`${baseUrl}/wishlists/demo-jordan-favorites`, { waitUntil: "domcontentloaded" });
    await ownerPage.waitForTimeout(2000);
    const boardGameRow = ownerPage.locator("tr").filter({ hasText: "Cooperative Board Game" });
    await boardGameRow.getByRole("button", { name: "Show gift options for Cooperative Board Game" }).click();
    const boardGameCoordination = ownerPage.getByRole("region", { name: "Gift coordination for Cooperative Board Game" });
    await boardGameCoordination.getByRole("button", { name: "Reserve this item" }).click();
    await boardGameRow.getByText("Reserved by you", { exact: true }).waitFor({ state: "visible" });
    await ownerPage.goto(`${baseUrl}/`, { waitUntil: "domcontentloaded" });
    const nudge = ownerPage.getByTestId("upcoming-birthday").filter({ hasText: "JordanDemo" }).getByTestId("birthday-gift-nudge");
    await nudge.getByText("1 gift still to buy").waitFor({ state: "visible" });
    if (await nudge.locator("a").getAttribute("href") !== "/gift-plan") {
      throw new Error("The birthday nudge did not link to the gift plan.");
    }
    await screenshot(ownerPage, "dashboard-birthday-gift-nudge.png");
    const releaseBoardGame = await ownerContext.request.delete(
      `${baseUrl}/api/gift-plan/demo-jordan-favorites/items/demo-board-game`);
    if (!releaseBoardGame.ok()) {
      throw new Error(`Releasing Jordan's gift returned ${releaseBoardGame.status()}.`);
    }
    await ownerPage.reload({ waitUntil: "domcontentloaded" });
    await ownerPage.getByTestId("upcoming-birthday").filter({ hasText: "JordanDemo" }).waitFor({ state: "visible" });
    if (await ownerPage.getByTestId("birthday-gift-nudge").count() !== 0) {
      throw new Error("The birthday nudge stayed after the gift was released.");
    }
    const upcoming = await (await ownerContext.request.get(`${baseUrl}/api/birthdays/upcoming`)).json();
    if (upcoming.length !== 1 || upcoming[0].userName !== "JordanDemo" || "year" in upcoming[0] || "email" in upcoming[0]) {
      throw new Error(`Unexpected upcoming birthdays payload: ${JSON.stringify(upcoming)}`);
    }
    await ownerPage.goto(`${baseUrl}/Account/Manage/GiftProfile?section=birthday`, { waitUntil: "domcontentloaded" });
    await ownerPage.locator("#birthday-month").selectOption("12");
    await ownerPage.locator("#birthday-day").selectOption("25");
    await ownerPage.locator("#save-birthday").click();
    await ownerPage.getByText("Your birthday has been saved.").waitFor({ state: "visible" });
    await screenshot(ownerPage, "account-birthday.png");
    const saved = await (await ownerContext.request.get(`${baseUrl}/api/birthdays/me`)).json();
    if (saved.month !== 12 || saved.day !== 25) {
      throw new Error(`Birthday was not saved: ${JSON.stringify(saved)}`);
    }
    await ownerPage.locator("#birthday-month").selectOption("0");
    await ownerPage.locator("#birthday-day").selectOption("0");
    await ownerPage.locator("#save-birthday").click();
    await ownerPage.getByText("Your birthday is no longer shared.").waitFor({ state: "visible" });
    await ownerPage.setViewportSize({ width: 390, height: 844 });
    await ownerPage.goto(`${baseUrl}/`, { waitUntil: "domcontentloaded" });
    await birthdayPanel.waitFor({ state: "visible" });
    await assertNoHorizontalScroll(ownerPage, "dashboard birthdays");
    await screenshot(ownerPage, "dashboard-birthdays-mobile.png");
    await ownerPage.setViewportSize({ width: 1280, height: 900 });
    await ownerPage.goto(`${baseUrl}/wishlists/demo-jordan-favorites`, { waitUntil: "domcontentloaded" });
    const hints = ownerPage.getByTestId("gift-profile");
    await hints.waitFor({ state: "visible" });
    await hints.getByText("Peanuts and scented candles").waitFor({ state: "visible" });
    await screenshot(ownerPage, "wishlist-gift-hints.png");
    await ownerPage.setViewportSize({ width: 390, height: 844 });
    await assertNoHorizontalScroll(ownerPage, "wishlist gift hints");
    await screenshot(ownerPage, "wishlist-gift-hints-mobile.png");
    const ownHints = await ownerContext.request.get(`${baseUrl}/api/gift-profile/wishlists/demo-family-gift-ideas`);
    if (ownHints.status() !== 204) {
      throw new Error(`An owner was served their own gift hints panel data (${ownHints.status()}).`);
    }
    const guestContext = await browser.newContext();
    await login(guestContext, "guest", guestEmail);
    const guestHints = await guestContext.request.get(`${baseUrl}/api/gift-profile/wishlists/demo-jordan-favorites`);
    if (guestHints.status() !== 204) {
      throw new Error(`A non-friend could read gift hints (${guestHints.status()}).`);
    }
    await guestContext.close();
    await ownerPage.setViewportSize({ width: 1280, height: 900 });
    await ownerPage.goto(`${baseUrl}/Account/Manage/GiftProfile`, { waitUntil: "domcontentloaded" });
    await ownerPage.locator("#gift-sizes").fill("Shirt L");
    await ownerPage.locator("#save-gift-hints").click();
    await ownerPage.getByText("Your gift hints have been saved.").waitFor({ state: "visible" });
    await screenshot(ownerPage, "account-gift-hints.png");
    const mine = await (await ownerContext.request.get(`${baseUrl}/api/gift-profile/me`)).json();
    if (mine.sizes !== "Shirt L") {
      throw new Error(`Gift hints were not saved: ${JSON.stringify(mine)}`);
    }
    await ownerPage.getByRole("link", { name: "Birthday", exact: true }).click();
    await ownerPage.locator("#birthday-month").selectOption("4");
    await ownerPage.locator("#birthday-day").selectOption("31");
    await ownerPage.locator("#save-birthday").click();
    await ownerPage.getByText("That date doesn't exist").waitFor({ state: "visible" });
    await ownerPage.getByRole("link", { name: "Gift hints", exact: true }).click();
    if (await ownerPage.locator("#gift-sizes").inputValue() !== "Shirt L") {
      throw new Error("A failed birthday submit blanked the saved gift hints.");
    }
    await ownerPage.goto(`${baseUrl}/Account/Manage/GiftProfile`, { waitUntil: "domcontentloaded" });
    await ownerPage.locator("#gift-sizes").fill("");
    await ownerPage.locator("#save-gift-hints").click();
    await ownerPage.getByText("Your gift hints have been saved.").waitFor({ state: "visible" });
    await ownerContext.close();
    const anonymous = await browser.newContext();
    const anonymousBirthdays = await anonymous.request.get(`${baseUrl}/api/birthdays/upcoming`, { maxRedirects: 0 });
    if (anonymousBirthdays.ok()) {
      throw new Error("An anonymous visitor could request upcoming birthdays.");
    }
    const anonymousResponse = await anonymous.request.get(`${baseUrl}/api/gift-plan`, { maxRedirects: 0 });
    if (anonymousResponse.ok()) {
      throw new Error("An anonymous visitor could request a gift plan.");
    }
    await anonymous.close();
    if (diagnostics.browserErrors.length > 0 || diagnostics.failedResponses.length > 0) {
      throw new Error(`Gift plan diagnostics: ${[...diagnostics.browserErrors, ...diagnostics.failedResponses].join(" | ")}`);
    }
    assertions.push("gift hints appear on a friend's wishlist only for friends; non-friends and owners get 404 and the account form saves and clears them");
    assertions.push("friends' upcoming birthdays (month and day only) show on the dashboard within 30 days; the account form saves and clears one");
    assertions.push("gift plan groups the shopper's reservations by recipient; owners and anonymous visitors never see them");
    await context.close();
  }

  results.push({ scenario: "feature-day-outcomes", assertions });
}

async function verifyOccasionsJourney(browser, manifest, results) {
  const assertions = [];
  const pastEventId = "demo-summer-cookout-swap";
  const desktopViewport = { width: 1280, height: 900 };
  const mobileViewport = { width: 390, height: 844 };
  const personas = {
    owner: ownerEmail,
    friend: friendEmail,
    friend2: "playwright-friend2@openwish.local",
    guest: guestEmail
  };
  const contexts = [];
  const pages = [];

  const open = async (persona, viewport = desktopViewport) => {
    const context = await browser.newContext(
      viewport.width <= 640 ? { viewport, isMobile: true } : { viewport });
    contexts.push(context);
    const page = await context.newPage();
    const diagnostics = monitorPage(page);
    await login(context, persona, personas[persona]);
    pages.push({ persona, diagnostics });
    return { context, page };
  };
  const api = (context, method, route, data) =>
    context.request.fetch(`${baseUrl}${route}`, { method, data, maxRedirects: 0 });
  const readJson = async (response, description) => {
    if (!response.ok()) {
      throw new Error(`${description} returned ${response.status()}: ${await response.text()}`);
    }
    return response.json();
  };
  const assertStatus = (response, expected, description) => {
    if (response.status() !== expected) {
      throw new Error(`${description} returned ${response.status()}, expected ${expected}.`);
    }
  };
  const assertDenied = (response, description) => {
    const status = response.status();
    if (!(status === 401 || status === 403 || status === 404 || (status >= 300 && status < 400))) {
      throw new Error(`${description} was not denied (${status}).`);
    }
  };
  const settle = page => page.waitForTimeout(1500);
  const goto = async (page, route, expectedText) => {
    const response = await page.goto(`${baseUrl}${route}`, { waitUntil: "domcontentloaded" });
    if (!response?.ok()) {
      throw new Error(`${route} returned ${response?.status() ?? "no response"}.`);
    }
    if (expectedText) {
      await assertVisible(page, expectedText);
    }
    await settle(page);
  };
  const statusIs = (value, name, index) => value === name || value === index;
  const addItem = async (context, wishlistPublicId, item) => {
    const response = await api(context, "POST", `/api/wishlists/${wishlistPublicId}/items`, item);
    if (!response.ok()) {
      throw new Error(`Creating ${item.name} returned ${response.status()}: ${await response.text()}`);
    }
    const id = Number(response.headers().location?.split("/").filter(Boolean).at(-1));
    if (!Number.isInteger(id)) {
      throw new Error(`Creating ${item.name} did not return an item identifier.`);
    }
    return id;
  };

  const owner = await open("owner");
  const jordan = await open("friend");
  const casey = await open("friend2");
  const taylor = await open("guest");
  const anonymous = await browser.newContext();
  contexts.push(anonymous);
  const [ownerUser, jordanUser, caseyUser, taylorUser] = await Promise.all(
    [owner, jordan, casey, taylor].map(async persona =>
      readJson(await api(persona.context, "GET", "/api/account/user"), "Account lookup")));

  // Fixture: an owner wishlist attached to the finished cookout, with a duplicate pair and a gift to receive.
  const wishlistResponse = await readJson(
    await api(owner.context, "POST", "/api/wishlists", {
      name: "Kitchen Wishes",
      icon: "🍳",
      isPrivate: false,
      isFriendsOnly: false
    }),
    "Kitchen wishlist creation");
  const kitchenId = wishlistResponse.publicId;
  const attached = await api(owner.context, "POST", `/api/events/${pastEventId}/wishlists/attach`, {
    wishlistPublicId: kitchenId
  });
  if (!attached.ok()) {
    throw new Error(`Attaching the kitchen wishlist returned ${attached.status()}: ${await attached.text()}`);
  }
  const skilletName = "Cast-Iron Skillet";
  const skilletAgainName = "Cast-Iron Skillet, 12 inch";
  const apronName = "Linen Apron";
  const skilletId = await addItem(owner.context, kitchenId, {
    publicId: "occasions-skillet-given",
    name: skilletName,
    url: "https://example.com/skillet",
    price: 38
  });
  const skilletAgainId = await addItem(owner.context, kitchenId, {
    publicId: "occasions-skillet-again",
    name: skilletAgainName,
    url: "https://www.example.com/skillet/",
    price: 42
  });
  const apronId = await addItem(owner.context, kitchenId, {
    publicId: "occasions-linen-apron",
    name: apronName,
    price: 26
  });

  // A4: gift history and the duplicate-gift warning belong to the shopper alone.
  {
    const reserved = await api(casey.context, "POST", `/api/wishlists/${kitchenId}/items/${skilletId}/reserve`, {
      isAnonymous: false
    });
    if (!reserved.ok() || await reserved.json() !== true) {
      throw new Error(`Reserving the skillet returned ${reserved.status()}.`);
    }
    assertStatus(
      await api(casey.context, "PUT", `/api/gift-plan/${kitchenId}/items/occasions-skillet-given/purchased`, {
        isPurchased: true
      }),
      204,
      "Marking the skillet as bought");

    const plan = await readJson(await api(casey.context, "GET", "/api/gift-plan"), "Shopper gift plan");
    if (plan.recipients.length !== 0) {
      throw new Error(`A bought gift for a past occasion stayed on the to-buy plan: ${JSON.stringify(plan.recipients)}`);
    }
    const alexHistory = plan.history.find(recipient => recipient.recipientName === "AlexDemo");
    if (plan.history.length !== 1 || alexHistory?.items.length !== 1 ||
        alexHistory.items[0].itemName !== skilletName || !alexHistory.items[0].purchasedOn) {
      throw new Error(`Gift history did not list the given skillet: ${JSON.stringify(plan.history)}`);
    }
    if (JSON.stringify(plan).includes("@")) {
      throw new Error("The gift history disclosed an email address.");
    }

    for (const [name, persona] of [["list owner", owner], ["other shopper", jordan], ["non-member", taylor]]) {
      const otherPlan = await readJson(await api(persona.context, "GET", "/api/gift-plan"), `${name} gift plan`);
      if (JSON.stringify(otherPlan).includes(skilletName)) {
        throw new Error(`The ${name} could see the shopper's gift history.`);
      }
      const given = await readJson(
        await api(persona.context, "GET", `/api/gift-plan/${kitchenId}/items/${skilletAgainId}/given`),
        `${name} given-gift lookup`);
      if (given.length !== 0) {
        throw new Error(`The ${name} was told about the shopper's earlier gift: ${JSON.stringify(given)}`);
      }
    }
    const caseyGiven = await readJson(
      await api(casey.context, "GET", `/api/gift-plan/${kitchenId}/items/${skilletAgainId}/given`),
      "Shopper given-gift lookup");
    if (caseyGiven.length !== 1 || caseyGiven[0].recipientName !== "AlexDemo" ||
        caseyGiven[0].itemName !== skilletName || JSON.stringify(caseyGiven).includes("@")) {
      throw new Error(`The duplicate lookup was wrong: ${JSON.stringify(caseyGiven)}`);
    }
    const ownItem = await readJson(
      await api(casey.context, "GET", `/api/gift-plan/${kitchenId}/items/${skilletId}/given`),
      "Own-item given-gift lookup");
    if (ownItem.length !== 0) {
      throw new Error("An item was reported as a duplicate of itself.");
    }
    const unknownList = await api(casey.context, "GET", `/api/gift-plan/no-such-list/items/${skilletAgainId}/given`);
    if (!unknownList.ok() || (await unknownList.json()).length !== 0) {
      throw new Error("An unknown wishlist produced given-gift matches.");
    }
    assertDenied(await api(anonymous, "GET", `/api/gift-plan/${kitchenId}/items/${skilletAgainId}/given`),
      "Anonymous given-gift lookup");

    await goto(casey.page, "/gift-plan", "My gift plan");
    const planPage = casey.page.getByTestId("gift-plan");
    await planPage.getByTestId("gift-plan-nothing-to-buy").waitFor({ state: "visible" });
    const history = planPage.getByTestId("gift-history");
    await history.waitFor({ state: "visible" });
    await history.locator("summary").click();
    const historyRecipient = history.getByTestId("gift-history-recipient");
    await historyRecipient.getByText("AlexDemo").first().waitFor({ state: "visible" });
    const historyItem = history.getByTestId("gift-history-item");
    await historyItem.filter({ hasText: skilletName }).waitFor({ state: "visible" });
    if (await historyItem.count() !== 1 || await historyRecipient.count() !== 1) {
      throw new Error("The gift history rendered the wrong number of recipients or gifts.");
    }
    await screenshot(casey.page, "gift-history.png", true);

    const caseyMobile = await open("friend2", mobileViewport);
    await goto(caseyMobile.page, "/gift-plan", "My gift plan");
    const mobileHistory = caseyMobile.page.getByTestId("gift-history");
    await mobileHistory.locator("summary").click();
    await mobileHistory.getByTestId("gift-history-item").first().waitFor({ state: "visible" });
    await assertNoHorizontalScroll(caseyMobile.page, "gift history");
    await screenshot(caseyMobile.page, "gift-history-mobile.png", true);

    await goto(jordan.page, "/gift-plan", "My gift plan");
    if (await jordan.page.getByTestId("gift-history").count() !== 0) {
      throw new Error("Another shopper saw gift history they did not create.");
    }

    // The warning appears on the matching idea for the shopper only.
    await goto(casey.page, `/wishlists/${kitchenId}`, skilletAgainName);
    await casey.page.getByRole("button", { name: `Show gift options for ${skilletAgainName}` }).click();
    const warning = casey.page.getByTestId("duplicate-gift-warning");
    await warning.waitFor({ state: "visible" });
    const warningText = await warning.textContent();
    if (!warningText.includes("AlexDemo") || !warningText.includes("Reserve anyway?")) {
      throw new Error(`The duplicate warning was unclear: ${warningText}`);
    }
    await screenshot(casey.page, "duplicate-gift-warning.png", true);
    await goto(caseyMobile.page, `/wishlists/${kitchenId}`, skilletAgainName);
    await caseyMobile.page.getByRole("button", { name: `Show gift options for ${skilletAgainName}` }).first().click();
    await caseyMobile.page.getByTestId("duplicate-gift-warning").waitFor({ state: "visible" });
    await assertNoHorizontalScroll(caseyMobile.page, "duplicate gift warning");
    await screenshot(caseyMobile.page, "duplicate-gift-warning-mobile.png", true);

    await goto(jordan.page, `/wishlists/${kitchenId}`, skilletAgainName);
    await jordan.page.getByRole("button", { name: `Show gift options for ${skilletAgainName}` }).click();
    await jordan.page.getByRole("button", { name: "Reserve this item" }).first().waitFor({ state: "visible" });
    if (await jordan.page.getByTestId("duplicate-gift-warning").count() !== 0) {
      throw new Error("A shopper who gave nothing saw a duplicate-gift warning.");
    }
    await goto(owner.page, `/wishlists/${kitchenId}`, skilletAgainName);
    if (await owner.page.getByTestId("gift-history").count() !== 0) {
      throw new Error("The list owner saw gift history on their wishlist.");
    }
    if (await owner.page.getByTestId("duplicate-gift-warning").count() !== 0) {
      throw new Error("The list owner saw a duplicate-gift warning.");
    }
    assertions.push("gift history and duplicate-gift warning appear only to the shopper who bought the earlier gift; the owner, other shoppers, non-members and anonymous callers get nothing");
  }

  // A5: received ideas leave every view but the owner's, and the thank-you reaches only the reserver.
  {
    const reserved = await api(casey.context, "POST", `/api/wishlists/${kitchenId}/items/${apronId}/reserve`, {
      isAnonymous: true
    });
    if (!reserved.ok() || await reserved.json() !== true) {
      throw new Error(`Reserving the apron returned ${reserved.status()}.`);
    }
    const thankYou = "Thank you for the apron, it is perfect for Sunday pancakes!";

    assertDenied(
      await api(casey.context, "POST", `/api/wishlists/${kitchenId}/items/occasions-linen-apron/received`, { isReceived: true }),
      "A shopper marking an idea received");
    assertDenied(
      await api(anonymous, "POST", `/api/wishlists/${kitchenId}/items/occasions-linen-apron/received`, { isReceived: true }),
      "An anonymous caller marking an idea received");
    assertStatus(
      await api(owner.context, "POST", `/api/wishlists/${kitchenId}/items/occasions-linen-apron/received`, {
        isReceived: true,
        thankYouMessage: "x".repeat(301)
      }),
      400,
      "An over-long thank-you");
    assertStatus(
      await api(owner.context, "POST", `/api/wishlists/${manifest.wishlistPublicId}/items/demo-cast-iron-dutch-oven/received`, {
        isReceived: true
      }),
      400,
      "Marking an idea on a future event list as received");

    await goto(owner.page, `/wishlists/${manifest.wishlistPublicId}`, "Cast-Iron Dutch Oven");
    if (await owner.page.getByTestId("mark-received").count() !== 0) {
      throw new Error("Ideas on an upcoming event list offered a received action.");
    }

    await goto(owner.page, `/wishlists/${kitchenId}`, apronName);
    const apronRow = () => owner.page.locator("tr").filter({ hasText: apronName });
    await apronRow().getByTestId("mark-received").click();
    const form = owner.page.getByTestId("received-form");
    await form.waitFor({ state: "visible" });
    await form.getByTestId("received-thank-you").fill(thankYou);
    await screenshot(owner.page, "received-ideas-form.png", true);
    await form.getByTestId("confirm-received").click();
    const receivedSection = owner.page.getByTestId("received-section");
    await receivedSection.waitFor({ state: "visible" });
    await receivedSection.locator("summary").click();
    await receivedSection.locator('[data-received-item="occasions-linen-apron"]').waitFor({ state: "visible" });
    await apronRow().waitFor({ state: "detached" });
    const receivedText = await receivedSection.textContent();
    if (receivedText.includes("CaseyDemo") || receivedText.includes("JordanDemo") || receivedText.includes("@")) {
      throw new Error(`The received section revealed a giver: ${receivedText}`);
    }
    await screenshot(owner.page, "received-ideas.png", true);

    const ownerList = await readJson(await api(owner.context, "GET", `/api/wishlists/${kitchenId}`), "Owner wishlist");
    if (ownerList.items.some(item => item.publicId === "occasions-linen-apron") ||
        ownerList.receivedItems.length !== 1 ||
        ownerList.receivedItems[0].publicId !== "occasions-linen-apron" ||
        !ownerList.receivedItems[0].receivedOn) {
      throw new Error(`The owner's received ideas were wrong: ${JSON.stringify(ownerList.receivedItems)}`);
    }
    if (JSON.stringify(ownerList.receivedItems).includes("CaseyDemo")) {
      throw new Error("The owner's received ideas revealed who reserved them.");
    }
    for (const [name, persona] of [["other shopper", jordan], ["reserver", casey]]) {
      const shopperList = await readJson(await api(persona.context, "GET", `/api/wishlists/${kitchenId}`), `${name} wishlist`);
      if (shopperList.receivedItems.length !== 0 || JSON.stringify(shopperList).includes(apronName)) {
        throw new Error(`The ${name} could still see the received idea.`);
      }
      const itemList = await readJson(await api(persona.context, "GET", `/api/wishlists/${kitchenId}/items`), `${name} items`);
      if (JSON.stringify(itemList).includes(apronName)) {
        throw new Error(`The ${name} item list still included the received idea.`);
      }
    }
    const caseyPlan = await readJson(await api(casey.context, "GET", "/api/gift-plan"), "Reserver gift plan");
    if (JSON.stringify(caseyPlan).includes(apronName)) {
      throw new Error("A received idea stayed on the reserver's gift plan.");
    }

    const caseyNotifications = await readJson(await api(casey.context, "GET", "/api/notifications?includeRead=true"), "Reserver notifications");
    const thanks = caseyNotifications.filter(notification => notification.type === "ThankYou");
    if (thanks.length !== 1 || !thanks[0].message.includes(thankYou) || !thanks[0].message.includes("AlexDemo")) {
      throw new Error(`The reserver did not get the thank-you: ${JSON.stringify(thanks)}`);
    }
    for (const [name, persona] of [["other shopper", jordan], ["list owner", owner], ["non-member", taylor]]) {
      const notifications = await readJson(await api(persona.context, "GET", "/api/notifications?includeRead=true"), `${name} notifications`);
      if (notifications.some(notification => notification.type === "ThankYou" || notification.message?.includes(thankYou))) {
        throw new Error(`The ${name} received the private thank-you.`);
      }
    }

    await owner.page.setViewportSize(mobileViewport);
    await receivedSection.waitFor({ state: "visible" });
    await assertNoHorizontalScroll(owner.page, "received ideas");
    await screenshot(owner.page, "received-ideas-mobile.png", true);
    await owner.page.setViewportSize(desktopViewport);

    await receivedSection.getByTestId("move-back-to-wishlist").click();
    await apronRow().waitFor({ state: "visible" });
    await receivedSection.waitFor({ state: "detached" });
    const restored = await readJson(await api(casey.context, "GET", "/api/gift-plan"), "Restored gift plan");
    if (!restored.recipients.some(recipient => recipient.items.some(item => item.itemName === apronName))) {
      throw new Error("Moving an idea back did not restore the reserver's plan.");
    }
    const restoredList = await readJson(await api(jordan.context, "GET", `/api/wishlists/${kitchenId}`), "Restored wishlist");
    if (!restoredList.items.some(item => item.publicId === "occasions-linen-apron")) {
      throw new Error("Moving an idea back did not return it to shoppers.");
    }
    assertions.push("received ideas leave shoppers' views, show only in the owner's Received section, and the thank-you reaches only the reserver");
  }

  // D1: running an event again copies people and rules, avoids last year's pairings, and is organizer-only.
  {
    const newName = "Cookout Swap 2027";
    const nextYear = new Date();
    nextYear.setUTCFullYear(nextYear.getUTCFullYear() + 1);
    const nextYearIso = nextYear.toISOString().slice(0, 10);

    assertStatus(
      await api(jordan.context, "POST", `/api/events/${pastEventId}/run-again`, { name: newName, date: nextYear.toISOString() }),
      403,
      "A participant running the event again");
    assertStatus(
      await api(taylor.context, "POST", `/api/events/${pastEventId}/run-again`, { name: newName, date: nextYear.toISOString() }),
      404,
      "A non-member running the event again");
    assertDenied(
      await api(anonymous, "POST", `/api/events/${pastEventId}/run-again`, { name: newName, date: nextYear.toISOString() }),
      "An anonymous caller running the event again");
    assertStatus(
      await api(owner.context, "POST", `/api/events/${pastEventId}/run-again`, { name: "   ", date: nextYear.toISOString() }),
      400,
      "Running an event again without a name");

    const pastForJordan = await readJson(await api(jordan.context, "GET", `/api/events/${pastEventId}`), "Participant event");
    if (pastForJordan.copiedFromEventPublicId || pastForJordan.avoidsPreviousPairings) {
      throw new Error("A participant was shown organizer-only copy details.");
    }
    await goto(jordan.page, `/events/${pastEventId}`, "Summer Cookout Swap");
    if (await jordan.page.getByTestId("run-again").count() !== 0) {
      throw new Error("A participant was offered Run it again.");
    }

    await goto(owner.page, `/events/${pastEventId}?section=run-again`, "Summer Cookout Swap");
    const panel = owner.page.getByTestId("run-again");
    await panel.waitFor({ state: "visible" });
    await screenshot(owner.page, "run-again.png", true);
    await panel.getByTestId("run-again-open").click();
    await panel.getByTestId("run-again-name").fill("   ");
    await panel.getByTestId("run-again-submit").click();
    await panel.getByTestId("run-again-error").waitFor({ state: "visible" });
    await panel.getByTestId("run-again-name").fill(newName);
    await panel.getByTestId("run-again-date").fill(nextYearIso);
    await panel.getByTestId("run-again-cancel").click();
    await panel.getByTestId("run-again-name").waitFor({ state: "detached" });
    await panel.getByTestId("run-again-open").click();
    if (!await panel.getByTestId("run-again-avoid").isChecked()) {
      throw new Error("Running a drawn exchange again did not default to avoiding its matches.");
    }
    await screenshot(owner.page, "run-again-form.png", false, false, "[data-testid='run-again']");
    await panel.getByTestId("run-again-name").fill(newName);
    await panel.getByTestId("run-again-date").fill(nextYearIso);
    await panel.getByTestId("run-again-submit").click();
    await owner.page.waitForURL(/\/events\/[^/?]+\?rerun=1$/);
    const newEventId = new URL(owner.page.url()).pathname.split("/").filter(Boolean).at(-1);
    if (newEventId === pastEventId) {
      throw new Error("Running the event again reused the original event.");
    }
    await owner.page.getByTestId("rerun-success").waitFor({ state: "visible" });
    await owner.page.getByRole("heading", { name: newName, exact: true }).waitFor({ state: "visible" });
    await owner.page.locator(".event-page[aria-busy='false']").waitFor({ state: "visible" });
    if (await owner.page.getByTestId("run-again").count() !== 0) {
      throw new Error("A freshly copied event offered to run it again.");
    }
    const copiedFrom = owner.page.getByTestId("copied-from");
    await owner.page.getByRole("navigation", { name: "Event sections" }).getByRole("link", { name: "Event details" }).click();
    await copiedFrom.waitFor({ state: "visible" });
    if (await copiedFrom.getByRole("link", { name: "Summer Cookout Swap" }).getAttribute("href") !== `/events/${pastEventId}`) {
      throw new Error("The copied-from link did not point at the original event.");
    }
    await owner.page.getByRole("link", { name: "Exchange setup", exact: true }).click();
    await owner.page.getByTestId("avoid-last-year").waitFor({ state: "visible" });
    await settle(owner.page);
    await screenshot(owner.page, "run-again-result.png", true);

    // Past matches: organizer-only, changeable any time before the draw.
    assertStatus(await api(jordan.context, "GET", `/api/events/${newEventId}/past-exchanges`), 403, "A participant listing past exchanges");
    assertStatus(await api(taylor.context, "GET", `/api/events/${newEventId}/past-exchanges`), 404, "A non-member listing past exchanges");
    assertStatus(
      await api(jordan.context, "PUT", `/api/events/${newEventId}/avoid-past-pairings`, { previousEventPublicId: null }),
      403,
      "A participant changing past matches");
    const pastOptions = await readJson(await api(owner.context, "GET", `/api/events/${newEventId}/past-exchanges`), "Past exchanges");
    if (!pastOptions.some(option => option.publicId === pastEventId) || pastOptions.some(option => option.publicId === newEventId)) {
      throw new Error(`Past exchange options were wrong: ${JSON.stringify(pastOptions)}`);
    }
    await owner.page.getByTestId("avoid-last-year").getByRole("link", { name: "Change past matches" }).click();
    const pastMatches = owner.page.getByTestId("past-matches");
    const pastSelect = pastMatches.getByTestId("past-matches-select");
    await pastSelect.and(owner.page.locator("select:enabled")).waitFor({ state: "visible" });
    if (await pastSelect.inputValue() !== pastEventId) {
      throw new Error("Past matches did not preselect the exchange that was run again.");
    }
    await pastSelect.selectOption("");
    await pastMatches.getByTestId("past-matches-save").click();
    await pastMatches.getByTestId("past-matches-message").getByText("Repeat matches are allowed.").waitFor({ state: "visible" });
    if ((await readJson(await api(owner.context, "GET", `/api/events/${newEventId}`), "Repeats allowed")).avoidsPreviousPairings) {
      throw new Error("Allowing repeat matches did not save.");
    }
    await pastSelect.selectOption(pastEventId);
    await pastMatches.getByTestId("past-matches-save").click();
    await pastMatches.getByTestId("past-matches-message").getByText("No one will draw the same person").waitFor({ state: "visible" });
    await settle(owner.page);
    await screenshot(owner.page, "past-matches.png", false, false, "[data-testid='past-matches']");

    const created = await readJson(await api(owner.context, "GET", `/api/events/${newEventId}`), "Copied event");
    const copiedMembers = created.eventUsers.filter(member => member.user?.userName !== "AlexDemo");
    const memberNames = copiedMembers.map(member => member.user?.userName).sort();
    if (created.name !== newName || created.copiedFromEventPublicId !== pastEventId ||
        created.avoidsPreviousPairings !== true || !created.isGiftExchange || created.namesDrawnOn ||
        created.budget !== 40 || memberNames.join(",") !== "CaseyDemo,JordanDemo" ||
        copiedMembers.some(member => member.status !== "Pending") ||
        !created.date.startsWith(nextYearIso)) {
      throw new Error(`The copied event was wrong: ${JSON.stringify(created)}`);
    }
    if (created.eventWishlists.length !== 0 || created.giftExchanges.length !== 0) {
      throw new Error("The copied event carried over wishlists or pairings.");
    }

    // The copy keeps the original untouched.
    const original = await readJson(await api(owner.context, "GET", `/api/events/${pastEventId}`), "Original event");
    if (original.name !== "Summer Cookout Swap" || original.copiedFromEventPublicId) {
      throw new Error("Running the event again changed the original event.");
    }

    // Invitees see the invitation only: no copy details, no organizer actions.
    const pendingForJordan = await readJson(await api(jordan.context, "GET", `/api/events/${newEventId}`), "Invitee event");
    if (pendingForJordan.copiedFromEventPublicId || pendingForJordan.copiedFromEventName ||
        pendingForJordan.avoidsPreviousPairings || JSON.stringify(pendingForJordan).includes("Summer Cookout Swap")) {
      throw new Error("An invitee was shown the organizer-only copy details.");
    }
    const invitations = {};
    for (const [name, persona] of [["jordan", jordan], ["casey", casey]]) {
      const pending = await readJson(await api(persona.context, "GET", "/api/events/invitations/pending"), `${name} invitations`);
      const invitation = pending.find(item => item.event?.publicId === newEventId);
      if (!invitation) {
        throw new Error(`${name} did not receive a fresh invitation to the copied event.`);
      }
      invitations[name] = invitation.publicId;
    }
    // The synthetic SMTP is not configured, so add the fourth member directly instead of by email invitation.
    const holidayEvent = await readJson(await api(owner.context, "GET", "/api/events/demo-holiday-gift-exchange"), "Holiday event");
    const taylorMember = (holidayEvent.eventUsers ?? []).find(member => member.user?.email === taylorUser.email);
    if (!taylorMember?.userId) {
      throw new Error(`Could not resolve the fourth participant's user id: ${JSON.stringify((holidayEvent.eventUsers ?? []).map(m => Object.keys(m)))}`);
    }
    assertStatus(
      await api(owner.context, "POST", `/api/events/${newEventId}/users`, { userId: taylorMember.userId, role: "Participant" }),
      204,
      "Adding a fourth participant to the copy");
    for (const [name, persona] of [["jordan", jordan], ["casey", casey]]) {
      assertStatus(
        await api(persona.context, "POST", `/api/events/invitations/by-public-id/${invitations[name]}/accept`),
        204,
        `${name} accepting the copied event`);
    }

    await goto(jordan.page, `/events/${newEventId}`, newName);
    if (await jordan.page.getByTestId("copied-from").count() !== 0 || await jordan.page.getByTestId("run-again").count() !== 0 ||
        await jordan.page.getByTestId("avoid-last-year").count() !== 0) {
      throw new Error("An accepted participant saw organizer-only copy controls.");
    }
    const jordanView = await readJson(await api(jordan.context, "GET", `/api/events/${newEventId}`), "Participant copied event");
    if (jordanView.copiedFromEventPublicId || jordanView.avoidsPreviousPairings) {
      throw new Error("An accepted participant received copy details from the API.");
    }
    assertStatus(
      await api(casey.context, "POST", `/api/events/${newEventId}/run-again`, { name: "Not allowed", date: nextYear.toISOString() }),
      403,
      "An accepted participant running the copy again");

    // The mobile organizer view of the freshly copied event.
    const ownerMobile = await open("owner", mobileViewport);
    await goto(ownerMobile.page, `/events/${newEventId}?rerun=1`, newName);
    await ownerMobile.page.getByTestId("rerun-success").waitFor({ state: "visible" });
    await ownerMobile.page.getByTestId("avoid-last-year").waitFor({ state: "visible" });
    await assertNoHorizontalScroll(ownerMobile.page, "run it again");
    await screenshot(ownerMobile.page, "run-again-mobile.png", true);
    await goto(ownerMobile.page, `/events/${newEventId}?section=gift-exchange`, newName);
    await ownerMobile.page.getByTestId("past-matches-select").and(ownerMobile.page.locator("select:enabled")).waitFor({ state: "visible" });
    await assertNoHorizontalScroll(ownerMobile.page, "past matches");
    await screenshot(ownerMobile.page, "past-matches-mobile.png", false, false, "[data-testid='past-matches']");

    assertStatus(await api(owner.context, "POST", `/api/events/${newEventId}/draw-names`), 200, "Drawing the copied exchange");
    const receivers = {};
    for (const [name, persona] of [["AlexDemo", owner], ["JordanDemo", jordan], ["CaseyDemo", casey], ["TaylorDemo", taylor]]) {
      const mine = await readJson(await api(persona.context, "GET", `/api/events/${newEventId}/my-gift-exchange`), `${name} pairing`);
      receivers[name] = mine.receiver?.userName;
    }
    if (receivers.AlexDemo === "JordanDemo" || receivers.JordanDemo === "AlexDemo") {
      throw new Error(`The new draw repeated last year's pairings: ${JSON.stringify(receivers)}`);
    }
    if (new Set(Object.values(receivers)).size !== 4 ||
        Object.entries(receivers).some(([giver, receiver]) => !receiver || giver === receiver)) {
      throw new Error(`The new draw was not a valid exchange: ${JSON.stringify(receivers)}`);
    }
    await goto(owner.page, `/events/${newEventId}?section=event-wishlists`, newName);
    const setupAfterDraw = owner.page.locator(".gift-exchange-setup");
    await setupAfterDraw.getByText("Next: Add your wishlist").waitFor({ state: "visible" });
    if (await owner.page.getByRole("navigation", { name: "Event sections" }).getByRole("link", { name: "Exchange setup", exact: true }).count()) {
      throw new Error("The exchange setup tab stayed after the draw instead of moving into Wishlists.");
    }
    await settle(owner.page);
    await screenshot(owner.page, "setup-after-draw.png", false, false, ".gift-exchange-setup");

    // The section menu follows the page on wide screens.
    const scrolled = await owner.page.evaluate(() => {
      window.scrollTo({ top: document.documentElement.scrollHeight, behavior: "instant" });
      return window.scrollY;
    });
    const menuBox = await owner.page.locator(".page-sections-menu").boundingBox();
    if (scrolled < 400 || !menuBox || menuBox.y < 0 || menuBox.y > 120) {
      throw new Error(`The section menu did not stay in view while scrolling ${scrolled}px: ${JSON.stringify(menuBox)}`);
    }
    await screenshot(owner.page, "sticky-section-menu.png", false, true);
    await goto(owner.page, `/events/${newEventId}`, newName);
    if (await owner.page.getByTestId("avoid-last-year").count() !== 0) {
      throw new Error("The fresh-pairings note stayed after names were drawn.");
    }
    assertions.push("Run it again copies people and rules as pending invitations, links back for the organizer only, avoids last year's pairings, and rejects participants, outsiders and anonymous callers");
  }

  // C2: connect in person with a one-time code.
  {
    const caseyFriendsBefore = await readJson(await api(casey.context, "GET", "/api/friends"), "Casey friends");
    if (caseyFriendsBefore.some(friend => friend.userName === "TaylorDemo")) {
      throw new Error("The connect-in-person fixture personas were already friends.");
    }
    const codeFrom = async page => {
      await page.getByTestId("connect-code").waitFor({ state: "visible" });
      const code = (await page.getByTestId("connect-code").textContent()).replace(/\s/g, "");
      if (!/^[A-HJKMNP-Z2-9]{8}$/.test(code)) {
        throw new Error(`The displayed connection code was malformed: ${code}`);
      }
      return code;
    };
    const preview = async (persona, code) => readJson(
      await api(persona.context, "POST", "/api/friends/join/preview", { code }), "Code preview");

    await goto(casey.page, "/friends?section=in-person", "Connect in person");
    const connect = casey.page.getByTestId("connect-in-person");
    await connect.waitFor({ state: "visible" });
    await connect.getByTestId("connect-generate").click();
    await connect.getByTestId("connect-code-panel").waitFor({ state: "visible" });
    await connect.getByTestId("connect-qr").locator("svg").waitFor({ state: "visible" });
    await connect.getByTestId("connect-expiry").getByText("Expires at").waitFor({ state: "visible" });
    const firstCode = await codeFrom(casey.page);
    await screenshot(casey.page, "connect-in-person.png", true);

    const valid = await preview(taylor, firstCode);
    if (!statusIs(valid.status, "Valid", 0) || valid.displayName !== "CaseyDemo" ||
        JSON.stringify(valid).includes("@") || Object.keys(valid).sort().join(",") !== "displayName,status") {
      throw new Error(`The code preview leaked or was wrong: ${JSON.stringify(valid)}`);
    }
    await goto(casey.page, `/friends/join/${firstCode}`, "own code");
    await casey.page.getByTestId("join-own").waitFor({ state: "visible" });
    const ownPreview = await preview(casey, firstCode);
    if (!statusIs(ownPreview.status, "OwnCode", 2) || ownPreview.displayName) {
      throw new Error(`Redeeming one's own code was not refused: ${JSON.stringify(ownPreview)}`);
    }
    const ownRedeem = await readJson(
      await api(casey.context, "POST", "/api/friends/join/redeem", { code: firstCode }), "Own code redemption");
    if (statusIs(ownRedeem.status, "Connected", 4)) {
      throw new Error("A person connected with themselves.");
    }

    await goto(casey.page, "/friends?section=in-person", "Connect in person");
    await casey.page.getByTestId("connect-generate").click();
    await casey.page.getByTestId("connect-code-panel").waitFor({ state: "visible" });
    const secondCode = await codeFrom(casey.page);
    if (secondCode === firstCode) {
      throw new Error("A new connection code repeated the previous one.");
    }
    await casey.page.getByTestId("connect-cancel").click();
    await casey.page.getByTestId("connect-code-panel").waitFor({ state: "detached" });
    await casey.page.getByText("Your code no longer works.").waitFor({ state: "visible" });
    for (const code of [firstCode, secondCode]) {
      const stale = await preview(taylor, code);
      if (!statusIs(stale.status, "Invalid", 3) || stale.displayName) {
        throw new Error(`A replaced or cancelled code still worked: ${JSON.stringify(stale)}`);
      }
    }
    await goto(taylor.page, `/friends/join/${secondCode}`, "expired");
    await taylor.page.getByTestId("join-invalid").waitFor({ state: "visible" });
    for (const code of ["ZZZZ2222", "not-a-code", "0000-0000"]) {
      const unknown = await preview(taylor, code);
      if (!statusIs(unknown.status, "Invalid", 3) || unknown.displayName) {
        throw new Error(`An unknown code was accepted: ${code}`);
      }
    }
    const unknownRedeem = await readJson(
      await api(taylor.context, "POST", "/api/friends/join/redeem", { code: "ZZZZ2222" }), "Unknown code redemption");
    if (!statusIs(unknownRedeem.status, "Invalid", 3)) {
      throw new Error("Redeeming an unknown code did not fail.");
    }
    assertDenied(
      await api(anonymous, "POST", "/api/friends/join/preview", { code: firstCode }),
      "Anonymous code preview");
    assertDenied(await api(anonymous, "POST", "/api/friends/join/code"), "Anonymous code creation");

    const caseyMobile = await open("friend2", mobileViewport);
    await goto(caseyMobile.page, "/friends?section=in-person", "Connect in person");
    await caseyMobile.page.getByTestId("connect-generate").click();
    await caseyMobile.page.getByTestId("connect-code-panel").waitFor({ state: "visible" });
    const regenerated = await codeFrom(caseyMobile.page);
    await caseyMobile.page.getByTestId("connect-regenerate").click();
    await caseyMobile.page.waitForFunction(
      previous => {
        const text = document.querySelector('[data-testid="connect-code"]')?.textContent?.replace(/\s/g, "");
        return text && text !== previous;
      },
      regenerated);
    const thirdCode = await codeFrom(caseyMobile.page);
    await assertNoHorizontalScroll(caseyMobile.page, "connect in person");
    await screenshot(caseyMobile.page, "connect-in-person-mobile.png", true);
    const replaced = await preview(taylor, regenerated);
    if (!statusIs(replaced.status, "Invalid", 3)) {
      throw new Error("A regenerated code still worked.");
    }

    // The confirm page, then typing the code into the Friends page on a phone.
    await goto(taylor.page, `/friends/join/${thirdCode}`, "Connect with CaseyDemo?");
    await taylor.page.getByTestId("join-confirm-title").waitFor({ state: "visible" });
    await screenshot(taylor.page, "friend-join-confirm.png", true);
    const taylorMobile = await open("guest", mobileViewport);
    await goto(taylorMobile.page, "/friends?section=in-person", "Connect in person");
    const typed = `${thirdCode.slice(0, 4).toLowerCase()}-${thirdCode.slice(4).toLowerCase()}`;
    await taylorMobile.page.getByTestId("join-code-input").fill(typed);
    await taylorMobile.page.getByTestId("join-code-submit").click();
    await taylorMobile.page.waitForURL(/\/friends\/join\//);
    await taylorMobile.page.getByTestId("join-confirm-title").getByText("CaseyDemo").waitFor({ state: "visible" });
    if ((await taylorMobile.page.getByTestId("friend-join").textContent()).includes("@")) {
      throw new Error("The join page disclosed an email address.");
    }
    await assertNoHorizontalScroll(taylorMobile.page, "friend join");
    await screenshot(taylorMobile.page, "friend-join-confirm-mobile.png", true);
    await settle(taylorMobile.page);
    await taylorMobile.page.getByTestId("join-confirm").click();
    await taylorMobile.page.getByTestId("join-success").getByText("CaseyDemo").waitFor({ state: "visible" });
    const joinLists = taylorMobile.page.getByTestId("join-view-lists");
    await joinLists.waitFor({ state: "visible" });
    if (!(await joinLists.evaluate(element => element === document.activeElement)) ||
        !(await joinLists.getAttribute("href"))?.includes("owner=CaseyDemo")) {
      throw new Error("The joined page did not focus a link to the new friend's lists.");
    }

    const taylorFriends = await readJson(await api(taylor.context, "GET", "/api/friends"), "Taylor friends");
    const caseyFriends = await readJson(await api(casey.context, "GET", "/api/friends"), "Casey friends");
    if (!taylorFriends.some(friend => friend.userName === "CaseyDemo") ||
        !caseyFriends.some(friend => friend.userName === "TaylorDemo")) {
      throw new Error("Redeeming a code did not create a mutual friendship.");
    }
    const caseyNotifications = await readJson(await api(casey.context, "GET", "/api/notifications?includeRead=true"), "Casey notifications");
    if (!caseyNotifications.some(notification => notification.message?.includes("TaylorDemo connected with you in person"))) {
      throw new Error("The code owner was not told about the new connection.");
    }
    const reused = await readJson(
      await api(taylor.context, "POST", "/api/friends/join/redeem", { code: thirdCode }), "Reused code redemption");
    if (!statusIs(reused.status, "Invalid", 3)) {
      throw new Error("A one-time code was redeemed twice.");
    }
    await goto(taylor.page, `/friends/join/${thirdCode}`, "expired");
    await taylor.page.getByTestId("join-invalid").waitFor({ state: "visible" });

    const fourth = await readJson(await api(casey.context, "POST", "/api/friends/join/code"), "Code creation");
    const lifetimeMs = new Date(fourth.expiresOn).getTime() - Date.now();
    if (!/^[A-HJKMNP-Z2-9]{8}$/.test(fourth.code) || fourth.joinUrl !== `${baseUrl}/friends/join/${fourth.code}` ||
        !fourth.qrSvg.includes("<svg") || lifetimeMs < 14 * 60 * 1000 || lifetimeMs > 15.5 * 60 * 1000) {
      throw new Error(`The created code was wrong: ${JSON.stringify({ ...fourth, qrSvg: "..." })}`);
    }
    const already = await preview(taylor, fourth.code);
    if (!statusIs(already.status, "AlreadyFriends", 1) || already.displayName !== "CaseyDemo") {
      throw new Error(`Existing friends were not recognised: ${JSON.stringify(already)}`);
    }
    await goto(taylor.page, `/friends/join/${fourth.code}`, "already friends");
    await taylor.page.getByTestId("join-already").waitFor({ state: "visible" });
    assertStatus(await api(casey.context, "DELETE", "/api/friends/join/code"), 200, "Stopping sharing a code");
    const after = await preview(taylor, fourth.code);
    if (!statusIs(after.status, "Invalid", 3)) {
      throw new Error("A stopped code still worked.");
    }
    assertions.push("connection codes are one-time, expire or stop working, preview only a display name, and redeeming creates a mutual friendship");
  }

  for (const { persona, diagnostics } of pages) {
    if (diagnostics.browserErrors.length > 0 || diagnostics.failedResponses.length > 0) {
      throw new Error(
        `Occasions ${persona} diagnostics: ${[...diagnostics.browserErrors, ...diagnostics.failedResponses].join(" | ")}`);
    }
  }
  results.push({ scenario: "occasions-outcomes", assertions });
  for (const context of contexts) {
    await context.close();
  }
}

async function verifyOccasionRemindersJourney(browser, manifest, results) {
  const assertions = [];
  const contexts = [];
  const pages = [];
  const open = async (persona, email, viewport = { width: 1280, height: 900 }, options = {}) => {
    const context = await browser.newContext(
      viewport.width <= 640 ? { viewport, isMobile: true, ...options } : { viewport, ...options });
    contexts.push(context);
    const page = await context.newPage();
    pages.push({ persona, diagnostics: monitorPage(page) });
    await login(context, persona, email);
    return { context, page };
  };
  const eventDay = new Date();
  eventDay.setUTCDate(eventDay.getUTCDate() + 5);
  eventDay.setUTCHours(0, 0, 0, 0);
  const compactDay = eventDay.toISOString().slice(0, 10).replaceAll("-", "");

  const owner = await open("owner", ownerEmail);
  const jordan = await open("friend", friendEmail);
  const anonymous = await browser.newContext();
  contexts.push(anonymous);

  const created = await owner.context.request.post(`${baseUrl}/api/events`, {
    data: {
      name: "Reminder Swap, Office; 2026",
      description: "Bring a wrapped gift.",
      date: eventDay.toISOString(),
      isGiftExchange: true,
      giftExchangeStyle: "GiftExchange",
      tags: [],
      eventUsers: []
    }
  });
  if (!created.ok()) {
    throw new Error(`Creating the reminder event returned ${created.status()}: ${await created.text()}`);
  }
  const reminderEvent = await created.json();

  const calendarRoute = `${baseUrl}/api/events/${reminderEvent.publicId}/calendar.ics`;
  const calendar = await owner.context.request.get(calendarRoute);
  const calendarBody = (await calendar.text()).replaceAll("\r\n ", "");
  if (!calendar.ok() ||
      !calendar.headers()["content-type"]?.startsWith("text/calendar") ||
      !calendar.headers()["content-disposition"]?.includes("reminder-swap-office-2026.ics") ||
      !calendarBody.includes(`DTSTART;VALUE=DATE:${compactDay}`) ||
      !calendarBody.includes("SUMMARY:Reminder Swap\\, Office\\; 2026") ||
      !calendarBody.includes(`UID:${reminderEvent.publicId}@openwish`) ||
      !calendarBody.includes(`/events/${reminderEvent.publicId}`)) {
    throw new Error(`The calendar file was wrong (${calendar.status()}): ${calendarBody}`);
  }
  const outsider = await jordan.context.request.get(calendarRoute, { maxRedirects: 0 });
  if (![403, 404].includes(outsider.status())) {
    throw new Error(`A non-member could download the calendar file (${outsider.status()}).`);
  }
  const signedOut = await anonymous.request.get(calendarRoute, { maxRedirects: 0 });
  if (!(signedOut.status() === 401 || (signedOut.status() >= 300 && signedOut.status() < 400))) {
    throw new Error(`A signed-out visitor could download the calendar file (${signedOut.status()}).`);
  }
  assertions.push("the calendar file is an all-day event with escaped text and the event link, and is denied to non-members and signed-out visitors");

  // Dashboard reminder for the organizer; the non-member sees none.
  await owner.page.goto(`${baseUrl}/`, { waitUntil: "domcontentloaded" });
  const reminder = owner.page.getByTestId("occasion-reminder").filter({ hasText: "Draw names for Reminder Swap" });
  await reminder.waitFor({ state: "visible" });
  if (!(await reminder.innerText()).includes("in 5 days")) {
    throw new Error(`The draw reminder did not say when the exchange is: ${await reminder.innerText()}`);
  }
  await screenshot(owner.page, "dashboard-reminders.png");
  await jordan.page.goto(`${baseUrl}/`, { waitUntil: "domcontentloaded" });
  await jordan.page.getByRole("heading", { name: "Needs attention" }).waitFor({ state: "visible" });
  await jordan.page.waitForTimeout(1500);
  if (await jordan.page.getByText("Reminder Swap").count() > 0) {
    throw new Error("A non-member saw the organizer's reminder.");
  }
  // A pending invitee is not a member yet and cannot download the calendar; accepting grants it.
  const ownerFriends = await (await owner.context.request.get(`${baseUrl}/api/friends`)).json();
  const jordanFriend = ownerFriends.find(friend => friend.userName === "JordanDemo");
  if (!jordanFriend?.id) {
    throw new Error("The owner's friends did not include Jordan.");
  }
  const invited = await owner.context.request.post(
    `${baseUrl}/api/events/${reminderEvent.publicId}/invitations/user/${jordanFriend.id}`);
  if (!invited.ok()) {
    throw new Error(`Inviting Jordan returned ${invited.status()}: ${await invited.text()}`);
  }
  const pendingCalendar = await jordan.context.request.get(calendarRoute, { maxRedirects: 0 });
  if (pendingCalendar.status() !== 403) {
    throw new Error(`A pending invitee got ${pendingCalendar.status()} from the calendar route, expected 403.`);
  }
  const pendingInvitations = await (await jordan.context.request.get(`${baseUrl}/api/events/invitations/pending`)).json();
  const jordanInvitation = pendingInvitations.find(invitation => invitation.event?.publicId === reminderEvent.publicId);
  if (!jordanInvitation) {
    throw new Error("Jordan's pending invitation was not listed.");
  }
  const accepted = await jordan.context.request.post(
    `${baseUrl}/api/events/invitations/by-public-id/${jordanInvitation.publicId}/accept`);
  if (!accepted.ok()) {
    throw new Error(`Accepting the invitation returned ${accepted.status()}: ${await accepted.text()}`);
  }
  const acceptedCalendar = await jordan.context.request.get(calendarRoute);
  if (!acceptedCalendar.ok() || !(await acceptedCalendar.text()).includes("BEGIN:VCALENDAR")) {
    throw new Error(`An accepted participant got ${acceptedCalendar.status()} from the calendar route.`);
  }
  assertions.push("a pending invitee is denied the calendar file until they accept the invitation");
  await reminder.click();
  await owner.page.waitForURL(`**/events/${reminderEvent.publicId}/manage`);
  assertions.push("the organizer is reminded to draw names for an upcoming undrawn exchange, the reminder opens the event setup, and non-members see nothing");

  // Countdown and add-to-calendar on the event.
  await owner.page.goto(`${baseUrl}/events/${reminderEvent.publicId}`, { waitUntil: "networkidle" });
  const countdown = owner.page.getByTestId("event-countdown");
  await countdown.waitFor({ state: "visible" });
  if (!(await countdown.innerText()).includes("In 5 days")) {
    throw new Error(`The event page countdown was wrong: ${await countdown.innerText()}`);
  }
  const link = owner.page.getByTestId("add-to-calendar");
  await link.waitFor({ state: "visible" });
  if (await link.getAttribute("href") !== `/api/events/${reminderEvent.publicId}/calendar.ics`) {
    throw new Error("Add to calendar did not point at the calendar file.");
  }
  await assertMinimumTouchTarget(link, "Add to calendar");
  await screenshot(owner.page, "event-add-to-calendar.png");
  await owner.page.goto(`${baseUrl}/events`, { waitUntil: "domcontentloaded" });
  const card = owner.page.locator(".event-card").filter({ hasText: "Reminder Swap" });
  await card.getByTestId("event-countdown").waitFor({ state: "visible" });
  if ((await card.getByTestId("event-countdown").innerText()).trim() !== "In 5 days") {
    throw new Error("The event card countdown was wrong.");
  }
  await screenshot(owner.page, "events-countdown.png");
  assertions.push("event cards and the event page show how soon the occasion is, with an Add to calendar action");

  // Copy as text and print.
  const wishlistResponse = await owner.context.request.get(`${baseUrl}/api/wishlists/${manifest.wishlistPublicId}`);
  const wishlistName = (await wishlistResponse.json()).name;
  await owner.page.goto(`${baseUrl}/wishlists/${manifest.wishlistPublicId}`, { waitUntil: "domcontentloaded" });
  await owner.context.grantPermissions(["clipboard-read", "clipboard-write"], { origin: new URL(baseUrl).origin });
  // Capture the plain-HTTP fallback when the browser does not expose a readable clipboard.
  await owner.page.evaluate(() => {
    document.execCommand = command => {
      if (command === "copy") {
        window.__openWishLastCopy = document.activeElement?.value;
      }
      return true;
    };
  });
  const copyText = owner.page.locator("#copy-wishlist-text");
  await copyText.waitFor({ state: "visible" });
  await owner.page.waitForTimeout(1500);
  await copyText.click();
  await owner.page.getByRole("button", { name: "List copied" }).waitFor({ state: "visible" });
  const copied = await owner.page.evaluate(async () => {
    try {
      return await navigator.clipboard.readText();
    } catch {
      return window.__openWishLastCopy;
    }
  });
  if (!copied.startsWith(`${wishlistName}\n- `) || !copied.includes(`/wishlists/${manifest.wishlistPublicId}`) ||
      /reserved|comment/i.test(copied)) {
    throw new Error(`The copied list text was wrong: ${copied}`);
  }
  await screenshot(owner.page, "wishlist-copy-as-text.png");
  await owner.page.emulateMedia({ media: "print" });
  for (const selector of [".sidebar", ".hero-actions", ".top-row", ".search-filter-bar", ".organize"]) {
    if (await owner.page.locator(selector).first().isVisible()) {
      throw new Error(`${selector} is still visible when printing.`);
    }
  }
  const printedHeading = await owner.page.locator(".wishlist-hero h1").evaluate(
    element => getComputedStyle(element).color);
  if (printedHeading !== "rgb(0, 0, 0)") {
    throw new Error(`The printed wishlist heading was ${printedHeading}, expected black on white.`);
  }
  await owner.page.emulateMedia({ media: "screen" });
  assertions.push("a wishlist can be copied as plain text without reservations or comments, and printing hides navigation and controls");

  for (const { persona, diagnostics } of pages) {
    if (diagnostics.browserErrors.length > 0 || diagnostics.failedResponses.length > 0) {
      throw new Error(
        `Occasion reminders ${persona} diagnostics: ${[...diagnostics.browserErrors, ...diagnostics.failedResponses].join(" | ")}`);
    }
  }

  const mobile = await open("owner", ownerEmail, { width: 390, height: 844 });
  await mobile.page.goto(`${baseUrl}/`, { waitUntil: "domcontentloaded" });
  await mobile.page.getByTestId("occasion-reminder").first().waitFor({ state: "visible" });
  await assertNoHorizontalScroll(mobile.page, "Mobile dashboard reminders");
  await screenshot(mobile.page, "dashboard-reminders-mobile.png");
  await mobile.page.goto(`${baseUrl}/events/${reminderEvent.publicId}`, { waitUntil: "domcontentloaded" });
  await mobile.page.getByTestId("add-to-calendar").waitFor({ state: "visible" });
  await assertNoHorizontalScroll(mobile.page, "Mobile event header");
  await screenshot(mobile.page, "event-add-to-calendar-mobile.png");
  const mobileDiagnostics = pages.at(-1).diagnostics;
  if (mobileDiagnostics.browserErrors.length > 0 || mobileDiagnostics.failedResponses.length > 0) {
    throw new Error(`Mobile reminders diagnostics: ${[...mobileDiagnostics.browserErrors, ...mobileDiagnostics.failedResponses].join(" | ")}`);
  }

  results.push({ scenario: "occasion-reminders", assertions });
  for (const context of contexts) {
    await context.close();
  }
}

async function verifyMobileJourney(browser, manifest, results) {
  const context = await browser.newContext({
    viewport: { width: 390, height: 844 },
    isMobile: true
  });
  const page = await context.newPage();
  const diagnostics = monitorPage(page);
  const visitedRoutes = [];
  const loginStatus = await login(context, "owner", ownerEmail);

  await visit(page, "/", "Quick add an idea", visitedRoutes);
  await assertVisible(page, "Family Gift Ideas");
  await assertReturningDashboardWelcome(page);
  await assertResponsiveWidths(page, [{ width: 390, height: 844 }]);
  const welcomeBox = await page.locator(".dashboard-welcome").boundingBox();
  if (!welcomeBox || welcomeBox.height > 260) {
    throw new Error(`The returning mobile dashboard welcome is too tall (${welcomeBox?.height}px).`);
  }
  await screenshot(page, "home-mobile.png");
  await assertDashboardWelcomeWrapsLongNames(
    page,
    ".dashboard-welcome",
    [".dashboard-welcome-copy h1", ".dashboard-welcome-copy p"],
    "The returning mobile dashboard welcome"
  );
  const navigationToggle = page.locator(".navbar-toggler");
  if (await navigationToggle.getAttribute("aria-expanded") !== "false") {
    throw new Error("The closed mobile navigation did not expose its collapsed state.");
  }
  await page.evaluate(() => window.theme.setPreference("light"));
  await navigationToggle.check({ force: true });
  if (await navigationToggle.getAttribute("aria-expanded") !== "true") {
    throw new Error("Opening mobile navigation did not expose its expanded state.");
  }
  await assertNavigationTheme(page, "light");
  await screenshot(page, "navigation-mobile.png");
  await page.locator("#primary-navigation .settings-summary").scrollIntoViewIfNeeded();
  await screenshot(page, "navigation-footer-mobile.png", false, true);
  await page.evaluate(() => window.theme.setPreference("dark"));
  await assertNavigationTheme(page, "dark");
  await screenshot(page, "navigation-mobile-dark.png");
  await page.evaluate(() => window.theme.setPreference("system"));
  await navigationToggle.uncheck({ force: true });
  if (await navigationToggle.getAttribute("aria-expanded") !== "false") {
    throw new Error("Closing mobile navigation did not expose its collapsed state.");
  }

  await visit(page, `/wishlists/${manifest.wishlistPublicId}`, "Family Gift Ideas", visitedRoutes);
  await assertVisible(page, "Noise-Cancelling Headphones");
  const mobileAddItem = page.getByRole("button", { name: "Add item", exact: true });
  const mobileViewToggle = page.getByRole("group", { name: "Wishlist view" });
  const [addItemPosition, controlsOverlap] = await Promise.all([
    mobileAddItem.evaluate(element => getComputedStyle(element).position),
    // Hydration can briefly replace the prerendered actions, so wait until both are present.
    page.waitForFunction(() => {
      const addItem = document.querySelector("#add-wishlist-item")?.getBoundingClientRect();
      const viewToggle = document.querySelector(".view-toggle")?.getBoundingClientRect();
      if (!addItem || !viewToggle) {
        return null;
      }

      return {
        overlap: !(
          addItem.right <= viewToggle.left ||
          addItem.left >= viewToggle.right ||
          addItem.bottom <= viewToggle.top ||
          addItem.top >= viewToggle.bottom
        )
      };
    }).then(handle => handle.jsonValue()).then(result => result.overlap)
  ]);
  if (addItemPosition === "fixed" || controlsOverlap) {
    throw new Error("The mobile add-item action obscured the wishlist view controls.");
  }
  await assertVisible(page, "Add item");
  await assertMinimumTouchTarget(mobileAddItem, "Mobile add-item action");
  const mobileAddItemBounds = await mobileAddItem.boundingBox();
  if (!mobileAddItemBounds || mobileAddItemBounds.width < 250) {
    throw new Error("The mobile add-item action did not span the available content width.");
  }
  await assertMinimumTouchTarget(
    mobileViewToggle.getByRole("button", { name: "Grid view" }),
    "Mobile grid-view action"
  );
  await assertMinimumTouchTarget(
    mobileViewToggle.getByRole("button", { name: "List view" }),
    "Mobile list-view action"
  );
  await page.getByRole("button", { name: "Filters", exact: true }).click();
  await assertMinimumTouchTarget(
    page.getByRole("button", { name: "High" }),
    "Mobile priority filter"
  );
  await assertMinimumTouchTarget(
    page.getByRole("button", { name: "Price" }),
    "Mobile sort action"
  );
  await page.getByRole("button", { name: "Filters", exact: true }).click();
  await assertMinimumTouchTarget(
    page.getByRole("button", { name: "Edit Noise-Cancelling Headphones" }),
    "Mobile grid item edit action"
  );
  await mobileViewToggle.getByRole("button", { name: "List view" }).click();
  await assertMinimumTouchTarget(
    page.getByRole("button", { name: "Edit Noise-Cancelling Headphones" }),
    "Mobile list item edit action"
  );
  await assertMinimumTouchTarget(
    page.getByRole("button", { name: "Remove Noise-Cancelling Headphones from most wanted" }),
    "Mobile most-wanted action"
  );
  await assertMinimumTouchTarget(
    page.getByRole("button", { name: "Move Cast-Iron Dutch Oven up" }),
    "Mobile move-up action"
  );
  await page.locator(".table-responsive").screenshot({
    path: path.join(walkthroughDirectory, "wishlist-ranking-mobile.png")
  });
  const mobileDeleteItem = page.getByRole("button", { name: "Delete Noise-Cancelling Headphones" });
  await mobileDeleteItem.click();
  const mobileItemDeleteDialog = page.getByRole("dialog", { name: "Delete item" });
  await mobileItemDeleteDialog.waitFor({ state: "visible" });
  await assertMinimumTouchTarget(
    mobileItemDeleteDialog.getByRole("button", { name: "Keep item" }),
    "Mobile keep-item action"
  );
  await assertMinimumTouchTarget(
    mobileItemDeleteDialog.getByRole("button", { name: "Delete item" }),
    "Mobile delete-item action"
  );
  await screenshot(page, "wishlist-item-delete-dialog-mobile.png", false);
  await mobileItemDeleteDialog.getByRole("button", { name: "Keep item" }).click();
  await mobileItemDeleteDialog.waitFor({ state: "detached" });
  if (!(await mobileDeleteItem.evaluate(element => element === document.activeElement))) {
    throw new Error("Cancelling mobile item deletion did not restore focus to its opener.");
  }
  await screenshot(page, "wishlist-mobile.png");

  await visit(page, "/add", "Add ideas from anywhere", visitedRoutes);
  if (await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth)) {
    throw new Error("Mobile quick add has horizontal overflow.");
  }
  await assertMinimumTouchTarget(page.getByRole("button", { name: "Continue" }), "Mobile quick add continue action");
  await screenshot(page, "quick-add-mobile.png");
  await visit(
    page,
    "/add?url=https%3A%2F%2Fgifts.example%2Fproducts%2Fhandmade-ceramic-tea-mug&title=Handmade%20Ceramic%20Tea%20Mug&price=28",
    "Choose a wishlist",
    visitedRoutes
  );
  const mobileWishlistChoice = page.getByRole("region", { name: "Choose a wishlist" })
    .getByRole("link", { name: /Family Gift Ideas/ });
  await mobileWishlistChoice.waitFor({ state: "visible" });
  await assertMinimumTouchTarget(mobileWishlistChoice, "Mobile wishlist choice");
  if (await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth)) {
    throw new Error("Mobile wishlist choice has horizontal overflow.");
  }
  await screenshot(page, "quick-add-capture-mobile.png");

  await visit(page, `/wishlists/${manifest.wishlistPublicId}/manage?section=event`, "Manage wishlist", visitedRoutes);
  // Measure the active panel after interactive activation replaces prerendered content.
  await page.locator('nav[aria-label="Wishlist settings sections"]:not([data-enhance-nav])')
    .locator('[aria-current="page"]').filter({ hasText: "Event connection" }).waitFor({ state: "visible" });
  const mobileEventConnection = page.getByRole("link", { name: "View event", exact: true });
  await mobileEventConnection.waitFor({ state: "visible" });
  await assertMinimumTouchTarget(
    mobileEventConnection,
    "Mobile event connection link"
  );
  await screenshot(page, "wishlist-management-mobile.png");

  await visit(page, "/events", "Holiday Gift Exchange", visitedRoutes);
  await screenshot(page, "events-mobile.png");

  await visit(page, `/events/${manifest.eventPublicId}`, "Your gift exchange match", visitedRoutes);
  await assertVisible(page, "JordanDemo");
  const mobileMatchAction = page.locator(".gift-match")
    .getByRole("link", { name: /Shop within .* budget/ });
  await assertMinimumTouchTarget(mobileMatchAction, "Mobile gift match wishlist action");
  await assertResponsiveWidths(page, [
    { width: 320, height: 568 },
    { width: 390, height: 844 },
    { width: 768, height: 600 }
  ]);
  await page.setViewportSize({ width: 390, height: 844 });
  await screenshot(page, "secret-santa-mobile.png");

  await visit(page, "/Account/Manage", "Profile", visitedRoutes);
  const accountNavigation = page.getByRole("navigation", { name: "Account settings" });
  await accountNavigation.waitFor({ state: "visible" });
  await assertMinimumTouchTarget(
    accountNavigation.getByRole("link", { name: "Profile", exact: true }),
    "Mobile account navigation link"
  );
  await screenshot(page, "account-settings-mobile.png");
  const twoFactorSettingsLink = accountNavigation.getByRole("link", { name: "Two-factor authentication" });
  if (await twoFactorSettingsLink.getAttribute("href") !== "/Account/Manage/TwoFactorAuthentication") {
    throw new Error("Mobile account navigation did not link to two-factor settings.");
  }
  await visit(page, "/Account/Manage/TwoFactorAuthentication", "Two-factor authentication is off.", visitedRoutes);
  const verifyAuthenticatorLink = page.getByRole("link", { name: "Verify authenticator code" });
  if (await verifyAuthenticatorLink.getAttribute("href") !== "Account/Manage/EnableAuthenticator") {
    throw new Error("Two-factor settings did not link to authenticator verification.");
  }
  await visit(page, "/Account/Manage/EnableAuthenticator", "Set up authenticator app", visitedRoutes);
  await assertMinimumTouchTarget(
    page.getByRole("button", { name: "Verify and enable 2FA" }),
    "Mobile authenticator verification action"
  );
  await assertResponsiveWidths(page, [
    { width: 320, height: 568 },
    { width: 390, height: 844 },
    { width: 768, height: 600 }
  ]);
  await page.setViewportSize({ width: 390, height: 844 });
  await page.locator("#shared-key").evaluate(element => {
    element.textContent = "key hidden in test evidence";
  });
  await screenshot(page, "authenticator-setup-mobile.png");
  await page.getByRole("link", { name: "Back to two-factor settings" }).click();
  await visit(page, "/Account/Manage/PersonalData", "Personal data", visitedRoutes);
  await page.getByRole("link", { name: "Review account deletion" }).click();
  const mobileKeepAccount = page.getByRole("link", { name: "Keep my account" });
  const mobileDeleteAccount = page.getByRole("button", { name: "Delete my account" });
  const [safeBox, destructiveBox] = await Promise.all([
    mobileKeepAccount.boundingBox(),
    mobileDeleteAccount.boundingBox()
  ]);
  if (!safeBox || !destructiveBox || safeBox.y >= destructiveBox.y) {
    throw new Error("Mobile account deletion did not display the safe action before deletion.");
  }
  await screenshot(page, "account-deletion-mobile.png");

  if (diagnostics.browserErrors.length > 0) {
    throw new Error(`Mobile browser errors: ${diagnostics.browserErrors.join(" | ")}`);
  }
  if (diagnostics.failedResponses.length > 0) {
    throw new Error(`Mobile failed responses: ${diagnostics.failedResponses.join(" | ")}`);
  }

  results.push({ scenario: "owner-mobile", loginStatus, visitedRoutes });
  await context.close();
}

async function verifyUnsharedMatchWishlist(browser, manifest, results) {
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
  const page = await context.newPage();
  const diagnostics = monitorPage(page);
  const loginStatus = await login(context, "owner", ownerEmail);
  const detachResponse = await context.request.delete(
    `${baseUrl}/api/events/${manifest.eventPublicId}/wishlists/${manifest.friendWishlistPublicId}`
  );
  if (!detachResponse.ok()) {
    throw new Error(`Detaching the synthetic recipient wishlist returned ${detachResponse.status()}.`);
  }

  await visit(page, `/events/${manifest.eventPublicId}`, "Your gift exchange match", []);
  const match = page.locator(".gift-match");
  await match.getByText(
    "JordanDemo hasn't shared a wishlist for this exchange yet. Check back for gift ideas.",
    { exact: true }
  )
    .waitFor({ state: "visible" });
  if (await match.getByRole("link", { name: /Shop within .* budget/ }).count() !== 0) {
    throw new Error("The gift match offered an unattached wishlist as a shopping action.");
  }
  await match.getByText("Your match stays private.").waitFor({ state: "visible" });
  await screenshot(page, "event-match-no-wishlist.png");

  if (diagnostics.browserErrors.length > 0 || diagnostics.failedResponses.length > 0) {
    throw new Error(
      `Unshared match browser errors: ${diagnostics.browserErrors.join(" | ")} ` +
      `${diagnostics.failedResponses.join(" | ")}`
    );
  }

  const friendContext = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
  const friendPage = await friendContext.newPage();
  await login(friendContext, "friend", friendEmail);
  await visit(
    friendPage,
    `/events/${manifest.eventPublicId}?section=event-wishlists`,
    "Help your gift giver choose something you'll love.",
    []
  );
  const postDrawWishlistReminder = friendPage.getByTestId("participant-add-wishlist-after-draw");
  await postDrawWishlistReminder.waitFor({ state: "visible" });
  await screenshot(friendPage, "event-wishlist-reminder-after-draw.png");
  await friendPage.setViewportSize({ width: 390, height: 844 });
  await screenshot(friendPage, "event-wishlist-reminder-after-draw-mobile.png");
  await friendPage.goto(`${baseUrl}/events/${manifest.eventPublicId}#event-wishlists`, { waitUntil: "domcontentloaded" });
  await postDrawWishlistReminder.waitFor({ state: "visible" });
  const addWishlist = postDrawWishlistReminder.getByRole("link", { name: "Add my wishlist", exact: true });
  const wishlistFormUrl = new URL(await addWishlist.getAttribute("href"), baseUrl);
  if (wishlistFormUrl.searchParams.get("section") !== "event-wishlists" ||
      wishlistFormUrl.hash !== "#event-wishlists-form") {
    throw new Error("The legacy wishlist fragment did not preserve the wishlist section in the form link.");
  }
  await addWishlist.click();
  await friendPage.waitForURL(wishlistFormUrl.href);
  await friendPage.reload();
  await friendPage.locator(".event-wishlist-manager").waitFor({ state: "visible" });
  await friendPage.getByRole("navigation", { name: "Event sections" })
    .locator('[aria-current="page"]').filter({ hasText: "Wishlists" }).waitFor();
  await friendContext.close();

  results.push({
    scenario: "match-without-wishlist",
    loginStatus,
    assertions: [
      "recipient without an attached wishlist has no dead-end shopping action",
      "a participant without a shared wishlist gets the post-draw reminder on desktop and mobile",
      "the wishlist form remains visible after following a legacy fragment and reloading"
    ]
  });
  await context.close();
}

async function verifyCirclesJourney(browser, manifest, results) {
  const assertions = [];
  const circleName = "Book club";
  const listName = "Book club picks";
  const owner = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const jordan = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const casey = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await owner.newPage();
  const jordanPage = await jordan.newPage();
  const diagnostics = [monitorPage(page), monitorPage(jordanPage)];
  const loginStatus = await login(owner, "owner", ownerEmail);
  await login(jordan, "friend", friendEmail);
  await login(casey, "friend2", "playwright-friend2@openwish.local");

  const json = async (context, method, route, data) => {
    const response = await context.request.fetch(`${baseUrl}${route}`, { method, data });
    if (!response.ok()) {
      throw new Error(`${method} ${route} returned ${response.status()}: ${await response.text()}`);
    }
    return response.status() === 204 || (await response.headers())["content-length"] === "0" ? null : response.json().catch(() => null);
  };
  const sees = async (context) =>
    (await json(context, "GET", "/api/wishlists/friends")).some(list => list.name === listName);

  const wishlist = await json(owner, "POST", "/api/wishlists", { name: listName, isFriendsOnly: true });
  const event = await json(owner, "POST", "/api/events", {
    name: "Book club night",
    date: new Date(Date.now() + 14 * 86400000).toISOString(),
    isGiftExchange: false,
    eventUsers: []
  });
  let circle = null;
  let emptyCircle = null;
  try {
    // Create the circle and add Jordan through the Friends page.
    await page.goto(`${baseUrl}/friends?section=circles`, { waitUntil: "domcontentloaded" });
    await page.waitForTimeout(2000);
    const panel = page.getByTestId("circles-panel");
    await panel.waitFor({ state: "visible" });
    await page.getByLabel("New circle name").fill(circleName);
    await page.getByRole("button", { name: "Create circle" }).click();
    const card = page.getByTestId("circle-card").filter({ hasText: circleName });
    await card.waitFor({ state: "visible" });
    await card.getByLabel(`Add a friend to ${circleName}`).selectOption({ label: "JordanDemo" });
    await card.getByRole("button", { name: `Add selected friend to ${circleName}` }).click();
    await card.getByRole("button", { name: `Remove JordanDemo from ${circleName}` }).waitFor({ state: "visible" });
    circle = (await json(owner, "GET", "/api/circles")).find(candidate => candidate.name === circleName);
    if (!circle || circle.members.length !== 1 || circle.members[0].userName !== "JordanDemo") {
      throw new Error(`Unexpected circle state: ${JSON.stringify(circle)}`);
    }
    assertions.push("a circle is created and a friend added from the Friends page, and its filter appears on the friend list");
    await screenshot(page, "friend-circles.png", true);
    await page.setViewportSize({ width: 390, height: 844 });
    await screenshot(page, "friend-circles-mobile.png", true);
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.getByRole("link", { name: "My friends", exact: true }).click();
    await page.getByRole("group", { name: "Filter friends by circle" }).waitFor({ state: "visible" });

    // Nobody sees the list before it is shared with the circle.
    if (await sees(jordan) || await sees(casey)) {
      throw new Error("A friends-only list was visible before it was shared.");
    }

    // Share the list with the circle from the list's sharing page.
    await page.goto(`${baseUrl}/wishlists/${wishlist.publicId}/manage?section=sharing`, { waitUntil: "domcontentloaded" });
    await page.waitForTimeout(2000);
    const share = page.getByTestId("circle-share");
    await share.waitFor({ state: "visible" });
    await share.getByLabel("Circle to share with").selectOption({ label: `${circleName} (1)` });
    await share.getByRole("button", { name: "Share with circle" }).click();
    await share.getByRole("button", { name: `Stop sharing with ${circleName}` }).waitFor({ state: "visible" });
    await share.scrollIntoViewIfNeeded();
    await page.waitForTimeout(300);
    await page.screenshot({ path: path.join(walkthroughDirectory, "circle-share-wishlist.png") });
    await page.setViewportSize({ width: 390, height: 844 });
    await share.scrollIntoViewIfNeeded();
    await page.waitForTimeout(300);
    await page.screenshot({ path: path.join(walkthroughDirectory, "circle-share-wishlist-mobile.png") });
    await page.setViewportSize({ width: 1280, height: 900 });

    if (!await sees(jordan)) {
      throw new Error("A circle member could not see the list shared with the circle.");
    }
    if (await sees(casey)) {
      throw new Error("A friend outside the circle could see the circle's list.");
    }
    assertions.push("sharing a list with a circle grants its members access and nobody else");

    // The sharing page says who has access through the circle and never claims a removal that did nothing.
    await page.getByTestId("friend-via-circle").filter({ hasText: `via ${circleName}` }).first().waitFor({ state: "visible" });
    await page.getByRole("button", { name: "Remove access for JordanDemo" }).click();
    await page.getByRole("alert").filter({ hasText: `JordanDemo sees this list through ${circleName}` }).waitFor({ state: "visible" });
    if (await page.getByText("Access removed for JordanDemo").count() > 0 || !await sees(jordan)) {
      throw new Error("Removing circle-only access reported success or changed access.");
    }
    await page.waitForTimeout(500);
    await page.screenshot({ path: path.join(walkthroughDirectory, "circle-access-via-circle.png") });
    await page.setViewportSize({ width: 390, height: 844 });
    await page.getByTestId("friend-via-circle").first().scrollIntoViewIfNeeded();
    await page.waitForTimeout(300);
    await page.screenshot({ path: path.join(walkthroughDirectory, "circle-access-via-circle-mobile.png") });
    await page.setViewportSize({ width: 1280, height: 900 });
    assertions.push("circle access is labelled 'via circle' and a no-op removal explains itself instead of claiming success");

    // The circles panel links to the shared list, and the circle filter offers its lists.
    await page.goto(`${baseUrl}/friends?section=circles`, { waitUntil: "domcontentloaded" });
    await page.waitForTimeout(2000);
    const sharedLink = page.getByTestId("circle-shared-lists").getByRole("link", { name: `Manage sharing for ${listName}` });
    await sharedLink.waitFor({ state: "visible" });
    if (!(await sharedLink.getAttribute("href")).endsWith(`/wishlists/${wishlist.publicId}/manage?section=sharing`)) {
      throw new Error("The circle's shared list did not link to its sharing page.");
    }
    await page.getByRole("link", { name: "My friends", exact: true }).click();
    await page.getByRole("group", { name: "Filter friends by circle" }).getByRole("button", { name: new RegExp(`^${circleName}`) }).click();
    await page.getByTestId("circle-filter-lists").getByRole("link", { name: `View lists from ${circleName}` }).waitFor({ state: "visible" });
    assertions.push("shared lists link to their sharing page and a circle filter links to the circle's lists");

    // An empty circle explains itself on Friends' wishlists.
    emptyCircle = await json(owner, "POST", "/api/circles", { name: "Empty crew" });
    await page.goto(`${baseUrl}/wishlists?tab=friends&circle=${emptyCircle.publicId}`, { waitUntil: "domcontentloaded" });
    await page.waitForTimeout(2000);
    await page.getByTestId("circle-empty-members").filter({ hasText: "Nobody is in Empty crew yet" }).waitFor({ state: "visible" });
    await screenshot(page, "circle-empty-wishlists.png");
    assertions.push("an empty circle explains why no lists appear and links to Friends");

    // A friend added later gains access without another step, and loses it when removed.
    const caseyId = (await json(owner, "GET", "/api/friends")).find(friend => friend.userName === "CaseyDemo").id;
    await json(owner, "POST", `/api/circles/${circle.publicId}/members`, { userId: caseyId });
    if (!await sees(casey)) {
      throw new Error("A friend added to the circle did not gain access.");
    }
    await json(owner, "DELETE", `/api/circles/${circle.publicId}/members/${caseyId}`);
    if (await sees(casey) || !await sees(jordan)) {
      throw new Error("Removing a member did not revoke only that member's access.");
    }
    await json(owner, "POST", `/api/circles/${circle.publicId}/members`, { userId: caseyId });
    assertions.push("members added later gain access and removed members lose it");

    // Invite the whole circle to an event with one click.
    await page.goto(`${baseUrl}/events/${event.publicId}?section=event-invitations`, { waitUntil: "domcontentloaded" });
    await page.waitForTimeout(2000);
    await page.getByRole("tab", { name: "From friends" }).click();
    const picker = page.getByTestId("invite-circles");
    await picker.waitFor({ state: "visible" });
    const circleButton = picker.getByRole("button", { name: `${circleName} (2)` });
    await circleButton.waitFor({ state: "visible" });
    await circleButton.click();
    await page.getByTestId("invite-circle-status").filter({ hasText: circleName }).waitFor({ state: "visible" });
    await picker.scrollIntoViewIfNeeded();
    await page.waitForTimeout(300);
    await page.screenshot({ path: path.join(walkthroughDirectory, "circle-event-invite.png") });
    assertions.push("a whole circle is picked for an event invitation in one step");

    // The member sees the list filtered by the circle.
    await jordanPage.goto(`${baseUrl}/wishlists?tab=friends&circle=${circle.publicId}`, { waitUntil: "domcontentloaded" });
    await page.waitForTimeout(2000);
    await jordanPage.getByText(listName).first().waitFor({ state: "visible" });
    await page.goto(`${baseUrl}/wishlists?tab=friends&circle=${circle.publicId}`, { waitUntil: "domcontentloaded" });
    await page.waitForTimeout(2000);
    const filter = page.getByTestId("friends-circle-filter");
    await filter.waitFor({ state: "visible" });
    await filter.getByRole("button", { name: circleName, pressed: true }).waitFor({ state: "visible" });
    await screenshot(page, "circle-wishlists-filter.png");
    await page.setViewportSize({ width: 390, height: 844 });
    await screenshot(page, "circle-wishlists-filter-mobile.png");
    await page.setViewportSize({ width: 1280, height: 900 });
    assertions.push("a circle filters the shared wishlists, and its link works for a member");
  } finally {
    if (circle) {
      await json(owner, "DELETE", `/api/circles/${circle.publicId}`);
    }
    if (emptyCircle) {
      await json(owner, "DELETE", `/api/circles/${emptyCircle.publicId}`);
    }
    await json(owner, "DELETE", `/api/wishlists/${wishlist.publicId}`);
    await json(owner, "DELETE", `/api/events/${event.publicId}`);
  }

  if (await sees(jordan)) {
    throw new Error("Deleting the shared list left it visible.");
  }
  for (const { browserErrors, failedResponses } of diagnostics) {
    if (browserErrors.length > 0 || failedResponses.length > 0) {
      throw new Error(`Circles journey errors: ${browserErrors.join(" | ")} ${failedResponses.join(" | ")}`);
    }
  }
  await owner.close();
  await jordan.close();
  await casey.close();
  results.push({ scenario: "friend-circles", loginStatus, assertions });
}

async function verifyDataPortabilityJourney(browser, results) {
  const assertions = [];
  const listName = "Portability picks";
  const importedName = `${listName} (imported)`;
  const owner = await browser.newContext({ viewport: { width: 1280, height: 900 }, acceptDownloads: true });
  const jordan = await browser.newContext({ viewport: { width: 1280, height: 900 }, acceptDownloads: true });
  const anonymous = await browser.newContext();
  const page = await owner.newPage();
  const jordanPage = await jordan.newPage();
  const diagnostics = [monitorPage(page), monitorPage(jordanPage)];
  const loginStatus = await login(owner, "owner", ownerEmail);
  await login(jordan, "friend", friendEmail);

  const json = async (context, method, route, data) => {
    const response = await context.request.fetch(`${baseUrl}${route}`, { method, data });
    if (!response.ok()) {
      throw new Error(`${method} ${route} returned ${response.status()}: ${await response.text()}`);
    }
    return response.status() === 204 || (await response.headers())["content-length"] === "0" ? null : response.json().catch(() => null);
  };
  const download = async (target, trigger) => {
    const [file] = await Promise.all([target.waitForEvent("download"), trigger()]);
    return { name: file.suggestedFilename(), text: await fs.readFile(await file.path(), "utf8") };
  };
  const createdLists = [];
  try {
    const wishlist = await json(owner, "POST", "/api/wishlists", { name: listName });
    createdLists.push(wishlist.publicId);
    const skillet = await owner.request.post(`${baseUrl}/api/wishlists/${wishlist.publicId}/items`, {
      data: { name: "Cast iron skillet, 12 inch", price: 38, url: "https://example.com/skillet", whereToBuy: "Hardware store", priority: 1 }
    });
    const skilletId = Number(skillet.headers().location?.split("/").filter(Boolean).at(-1));
    if (!skillet.ok() || !Number.isInteger(skilletId)) {
      throw new Error(`Creating the first idea failed: ${skillet.status()}`);
    }
    await json(owner, "POST", `/api/wishlists/${wishlist.publicId}/items`, { name: "=HYPERLINK(\"http://evil.example\",\"Click\")", price: 5 });
    await json(jordan, "POST", `/api/wishlists/${wishlist.publicId}/items/${skilletId}/reserve`, { isAnonymous: false });

    // The owner downloads one list as a spreadsheet; nothing about the reservation comes along.
    await page.goto(`${baseUrl}/wishlists/${wishlist.publicId}`, { waitUntil: "domcontentloaded" });
    await page.getByRole("heading", { name: listName }).waitFor({ state: "visible" });
    await page.getByText("Cast iron skillet, 12 inch").first().waitFor({ state: "visible" });
    const csvButton = page.locator("#download-wishlist-csv");
    await csvButton.waitFor({ state: "visible" });
    const listCsv = await download(page, () => csvButton.click());
    if (listCsv.name !== "Portability-picks.csv") {
      throw new Error(`The list download was named ${listCsv.name}.`);
    }
    const listLines = listCsv.text.replace(/^\uFEFF/, "").split("\r\n");
    if (listLines[0] !== "Idea,Price,Where to buy,Link,Priority,Most wanted,Notes,Currency" ||
        !listLines.includes("\"Cast iron skillet, 12 inch\",38.00,Hardware store,https://example.com/skillet,High,,,USD") ||
        !listCsv.text.includes("'=HYPERLINK(")) {
      throw new Error(`The list CSV is wrong: ${listCsv.text}`);
    }
    if (/reserv|JordanDemo|purchas/i.test(listCsv.text)) {
      throw new Error("The list CSV exposed reservation details to the owner.");
    }
    await page.getByText("Wishlist downloaded as a spreadsheet.").waitFor({ state: "visible" });
    assertions.push("the owner downloads a list as a CSV that keeps commas intact, neutralizes spreadsheet formulas, and carries no reservation details");
    await screenshot(page, "wishlist-download-csv.png");

    // A shopper downloads their private gift plan.
    await jordanPage.goto(`${baseUrl}/gift-plan`, { waitUntil: "domcontentloaded" });
    const planPage = jordanPage.getByTestId("gift-plan");
    await planPage.getByText("Cast iron skillet, 12 inch").first().waitFor({ state: "visible" });
    const planCsv = await download(jordanPage, () => planPage.getByTestId("gift-plan-download").click());
    if (planCsv.name !== "gift-plan.csv" ||
        !planCsv.text.includes("Cast iron skillet, 12 inch") ||
        !planCsv.text.includes(",To buy,") ||
        !planCsv.text.startsWith("\uFEFFRecipient,Gift,Price,Budget,Status,Occasion,Occasion date,Wishlist,Link,Price currency,Budget currency\r\n")) {
      throw new Error(`The gift plan CSV is wrong: ${planCsv.text}`);
    }
    await screenshot(jordanPage, "gift-plan-download-csv.png");
    assertions.push("a shopper downloads their own gift plan as a CSV with each gift's status");

    // Events download without people's emails or draw results.
    await page.goto(`${baseUrl}/events`, { waitUntil: "domcontentloaded" });
    const eventsButton = page.getByTestId("events-download");
    await eventsButton.waitFor({ state: "visible" });
    const eventsCsv = await download(page, () => eventsButton.click());
    if (eventsCsv.name !== "events.csv" ||
        !eventsCsv.text.includes("Event,Date,Budget,Gift exchange,Names drawn,Organizer,Description") ||
        eventsCsv.text.includes("@")) {
      throw new Error(`The events CSV is wrong: ${eventsCsv.text}`);
    }
    await screenshot(page, "events-download-csv.png");
    assertions.push("the events page downloads a CSV of event details without email addresses");

    // Export every list as JSON from the personal data page.
    await page.goto(`${baseUrl}/Account/Manage/PersonalData?section=wishlists`, { waitUntil: "domcontentloaded" });
    await page.getByTestId("export-wishlists").waitFor({ state: "visible" });
    await screenshot(page, "personal-data-portability.png");
    const exported = await download(page, () => page.getByTestId("export-wishlists").click());
    if (!/^openwish-wishlists-\d{4}-\d{2}-\d{2}\.json$/.test(exported.name)) {
      throw new Error(`The export was named ${exported.name}.`);
    }
    const exportFile = JSON.parse(exported.text.replace(/^\uFEFF/, ""));
    const exportedList = exportFile.lists.find(list => list.name === listName);
    if (exportFile.format !== "openwish-wishlists" || !exportedList || exportedList.items.length !== 2 ||
        exportedList.items[0].name !== "Cast iron skillet, 12 inch" || exportedList.items[0].price !== 38) {
      throw new Error(`The JSON export is wrong: ${exported.text}`);
    }
    if (/reserv|JordanDemo/i.test(exported.text)) {
      throw new Error("The JSON export exposed reservation details.");
    }
    const jordanExport = await json(jordan, "GET", "/api/portability/wishlists.json");
    if (jordanExport.lists.some(list => list.name === listName)) {
      throw new Error("A friend's export contained the owner's list.");
    }
    const anonymousExport = await anonymous.request.get(`${baseUrl}/api/portability/wishlists.json`, { maxRedirects: 0 });
    if (anonymousExport.status() === 200) {
      throw new Error("A signed-out visitor downloaded an export.");
    }
    const forgedImport = await owner.request.post(`${baseUrl}/api/portability/wishlists/import`, {
      multipart: { file: { name: "x.json", mimeType: "application/json", buffer: Buffer.from(exported.text) } },
      maxRedirects: 0
    });
    if (forgedImport.status() !== 400) {
      throw new Error(`An import without an antiforgery token returned ${forgedImport.status()}.`);
    }
    assertions.push("the JSON export holds only the caller's lists, and signed-out or forged requests are refused");

    // Import the file back, with an unsafe link slipped in.
    exportedList.items.push({ name: "Sneaky link", url: "javascript:alert(1)", status: "active" });
    const importForm = page.getByTestId("import-wishlists-form");
    await importForm.locator("input[type=file]").setInputFiles({
      name: "openwish-wishlists.json",
      mimeType: "application/json",
      buffer: Buffer.from(JSON.stringify({ ...exportFile, lists: [exportedList] }))
    });
    await importForm.getByRole("button", { name: "Import", exact: true }).click();
    await page.getByRole("alert").filter({ hasText: "Imported 1 list with 3 ideas." }).waitFor({ state: "visible" });
    const imported = (await json(owner, "GET", "/api/wishlists")).find(list => list.name === importedName);
    if (!imported || !imported.isPrivate) {
      throw new Error(`The imported list is missing or not private: ${JSON.stringify(imported)}`);
    }
    createdLists.push(imported.publicId);
    const importedItems = await json(owner, "GET", `/api/wishlists/${imported.publicId}/items`);
    if (importedItems.length !== 3 || importedItems.some(item => item.url?.startsWith("javascript:"))) {
      throw new Error(`The imported ideas are wrong: ${JSON.stringify(importedItems)}`);
    }
    if ((await json(jordan, "GET", "/api/wishlists/friends")).some(list => list.name === importedName)) {
      throw new Error("An imported list was visible to a friend.");
    }
    await screenshot(page, "personal-data-import.png");
    assertions.push("an exported file imports as a new private list with unsafe links dropped, invisible to friends");

    await importForm.locator("input[type=file]").setInputFiles({
      name: "notes.json", mimeType: "application/json", buffer: Buffer.from("{\"hello\":1}")
    });
    await importForm.getByRole("button", { name: "Import", exact: true }).click();
    await page.getByRole("alert").filter({ hasText: "That file is not an OpenWish wishlist export." }).waitFor({ state: "visible" });
    assertions.push("a file that is not an OpenWish export is rejected with a clear message");

    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(`${baseUrl}/Account/Manage/PersonalData?section=wishlists`, { waitUntil: "domcontentloaded" });
    await page.getByTestId("export-wishlists").waitFor({ state: "visible" });
    await assertNoHorizontalScroll(page, "Personal data portability");
    await assertMinimumTouchTarget(page.getByTestId("export-wishlists"), "Mobile export action");
    await screenshot(page, "personal-data-portability-mobile.png");
  } finally {
    for (const publicId of createdLists) {
      await owner.request.delete(`${baseUrl}/api/wishlists/${publicId}`);
    }
  }

  for (const { browserErrors, failedResponses } of diagnostics) {
    if (browserErrors.length > 0 || failedResponses.length > 0) {
      throw new Error(`Data portability journey errors: ${browserErrors.join(" | ")} ${failedResponses.join(" | ")}`);
    }
  }
  await owner.close();
  await jordan.close();
  await anonymous.close();
  results.push({ scenario: "data-portability", loginStatus, assertions });
}

// A real HTTP server on loopback inside the verifier container plays the third-party app.
const fakeAppPort = 4455;
const connectedApp = {
  clientId: "studio-demo",
  clientSecret: "verification-only-studio-secret-0123456789",
  name: "Studio Notebook",
  origin: `http://127.0.0.1:${fakeAppPort}`,
  redirectUri: `http://127.0.0.1:${fakeAppPort}/openwish/callback`
};

const studioCoatImage = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 120">
<rect width="120" height="120" rx="18" fill="#f3ece3"/>
<path d="M44 20h32l14 18-6 62H36l-6-62z" fill="#b98a5e"/>
<path d="M60 22v78" stroke="#8a6440" stroke-width="3"/>
<circle cx="66" cy="52" r="3" fill="#5c4026"/><circle cx="66" cy="68" r="3" fill="#5c4026"/>
</svg>`;

function fakeAppPage(heading, body) {
  return `<!doctype html><html lang="en"><head><meta charset="utf-8"><title>${heading}</title></head>
<body style="font-family:sans-serif;margin:3rem"><h1>${heading}</h1>${body}</body></html>`;
}

// Calls the integration API exactly as a third-party server would: bearer token only, no cookies.
async function connectedAppApi(token, method, route, body) {
  const response = await fetch(`${baseUrl}/api/integrations/v1/${route}`, {
    method,
    headers: {
      Authorization: `Bearer ${token}`,
      ...(body ? { "Content-Type": "application/json" } : {})
    },
    body: body ? JSON.stringify(body) : undefined
  });
  const text = await response.text();
  return {
    status: response.status,
    text,
    json: text ? JSON.parse(text) : null,
    wwwAuthenticate: response.headers.get("www-authenticate") ?? ""
  };
}

function buildAuthorizeUrl(state, challenge) {
  return `${baseUrl}/oauth/authorize?${new URLSearchParams({
    response_type: "code",
    client_id: connectedApp.clientId,
    redirect_uri: connectedApp.redirectUri,
    state,
    code_challenge: challenge,
    code_challenge_method: "S256",
    scope: "wishlist.items"
  })}`;
}

async function startFakeConnectedApp(flow) {
  const server = http.createServer(async (request, response) => {
    const requestUrl = new URL(request.url ?? "/", connectedApp.origin);
    const send = (status, contentType, body) => {
      response.writeHead(status, { "Content-Type": contentType });
      response.end(body);
    };

    if (requestUrl.pathname.endsWith(".svg")) {
      return send(200, "image/svg+xml", studioCoatImage);
    }

    if (requestUrl.pathname === "/openwish/callback") {
      const connected = await flow.onCallback(requestUrl);
      return send(
        200,
        "text/html; charset=utf-8",
        fakeAppPage(connected ? "Connected to OpenWish" : "OpenWish connection failed", "<p>You can close this tab.</p>"));
    }

    return send(
      200,
      "text/html; charset=utf-8",
      fakeAppPage(connectedApp.name, `<p>Your wardrobe wishlist.</p><a href="${flow.authorizeUrl}">Connect OpenWish</a>`));
  });
  await new Promise(resolve => server.listen(fakeAppPort, "127.0.0.1", resolve));
  return server;
}

async function verifyConnectedAppJourney(browser, results) {
  const assertions = [];
  const listName = "Winter wardrobe";
  const state = crypto.randomBytes(16).toString("base64url");
  const verifier = crypto.randomBytes(48).toString("base64url");
  const challenge = crypto.createHash("sha256").update(verifier).digest("base64url");
  const authorizeUrl = buildAuthorizeUrl(state, challenge);
  let token = null;
  let callbackProblem = null;

  const fakeApp = await startFakeConnectedApp({
    authorizeUrl,
    onCallback: async callbackUrl => {
      if (callbackUrl.searchParams.get("state") !== state) {
        callbackProblem = "The callback state did not match.";
        return false;
      }

      const response = await fetch(`${baseUrl}/oauth/token`, {
        method: "POST",
        headers: { "Content-Type": "application/x-www-form-urlencoded" },
        body: new URLSearchParams({
          grant_type: "authorization_code",
          code: callbackUrl.searchParams.get("code") ?? "",
          redirect_uri: connectedApp.redirectUri,
          client_id: connectedApp.clientId,
          client_secret: connectedApp.clientSecret,
          code_verifier: verifier
        })
      });
      const payload = await response.json();
      if (!response.ok) {
        callbackProblem = `Token exchange failed: ${JSON.stringify(payload)}`;
        return false;
      }

      token = payload;
      return true;
    }
  });

  try {
    await verifyConnectedAppFlow(browser, results, { assertions, listName, challenge, getToken: () => token, getProblem: () => callbackProblem });
  } finally {
    await new Promise(resolve => fakeApp.close(resolve));
  }
}

async function verifyConnectedAppFlow(browser, results, { assertions, listName, challenge, getToken, getProblem }) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  const diagnostics = monitorPage(page);
  const loginStatus = await login(context, "owner", ownerEmail);

  // The person starts in the other app, approves in OpenWish, and lands back in the app.
  await page.goto(`${connectedApp.origin}/`, { waitUntil: "domcontentloaded" });
  await page.getByRole("link", { name: "Connect OpenWish" }).click();
  await page.waitForURL(url => url.pathname === "/oauth/authorize");
  await page.getByRole("heading", { name: `Connect ${connectedApp.name}` }).waitFor({ state: "visible" });
  await page.getByRole("heading", { name: `${connectedApp.name} never sees` }).waitFor({ state: "visible" });
  for (const hidden of ["Reservations, purchases, or comments", "Hidden surprises others add for you"]) {
    await assertVisible(page, hidden);
  }
  if (await page.getByLabel("Allow all wishlists", { exact: true }).isChecked() ||
      !await page.getByLabel("Manage existing items in allowed lists", { exact: true }).isChecked()) {
    throw new Error("New consent must default to selected lists and managing existing items.");
  }
  assertions.push("all wishlists defaults off and managing existing items defaults on");
  const listChoices = page.getByRole("group", { name: `Lists ${connectedApp.name} can use` });
  for (const checked of await listChoices.locator('input[name="wishlist"]').all()) {
    await checked.uncheck();
  }
  await page.getByLabel("Start a new list for these ideas").check();
  await page.getByLabel("New list name").fill(listName);
  const approve = page.getByRole("button", { name: `Connect ${connectedApp.name}` });
  await assertMinimumTouchTarget(approve, "consent approve button");
  await screenshot(page, "connect-app-consent.png");
  await page.locator("#consent-existing-items").scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(walkthroughDirectory, "connect-app-permissions.png") });
  await approve.click();
  await page.waitForURL(url => url.origin === connectedApp.origin && url.pathname === "/openwish/callback");
  await page.getByRole("heading", { name: "Connected to OpenWish" }).waitFor({ state: "visible" });
  const token = getToken();
  if (getProblem() || !token?.access_token?.startsWith("owi_")) {
    throw new Error(getProblem() ?? "The connected app did not receive an access token.");
  }
  assertions.push("app connects through consent, state, PKCE, and a server-side code exchange");

  const me = await connectedAppApi(token.access_token, "GET", "me");
  const allowedList = me.json?.wishlists?.[0];
  if (me.status !== 200 || me.json.wishlists.length !== 1 || allowedList.name !== listName || !allowedList.isDefault) {
    throw new Error(`Unexpected connected profile: ${me.text}`);
  }

  // The app logs, edits, and removes ideas for the person.
  const coat = await connectedAppApi(token.access_token, "PUT", "items/external/piece-coat", {
    name: "Camel wool coat",
    description: "Single-breasted, size S",
    url: `${connectedApp.origin}/pieces/coat`,
    imageUrl: `${connectedApp.origin}/images/coat.svg`,
    price: 348,
    whereToBuy: "Maison Example",
    priority: 1
  });
  const scarf = await connectedAppApi(token.access_token, "PUT", "items/external/piece-scarf", {
    name: "Silk twill scarf",
    description: "Navy and cream",
    price: 95,
    priority: 2
  });
  const gloves = await connectedAppApi(token.access_token, "POST", "items", {
    name: "Leather gloves",
    externalId: "piece-gloves",
    price: 120
  });
  if (coat.status !== 201 || scarf.status !== 201 || gloves.status !== 201) {
    throw new Error(`Logging ideas failed: ${coat.status} ${scarf.status} ${gloves.status}`);
  }
  const coatUpdate = await connectedAppApi(token.access_token, "PUT", "items/external/piece-coat", {
    name: "Camel wool coat",
    description: "Single-breasted, size S",
    url: `${connectedApp.origin}/pieces/coat`,
    imageUrl: `${connectedApp.origin}/images/coat.svg`,
    price: 298,
    whereToBuy: "Maison Example"
  });
  if (coatUpdate.status !== 200 || coatUpdate.json.id !== coat.json.id || coatUpdate.json.priority !== 1) {
    throw new Error(`Editing an idea failed: ${coatUpdate.text}`);
  }
  const glovesRemoval = await connectedAppApi(token.access_token, "DELETE", "items/external/piece-gloves");
  if (glovesRemoval.status !== 204) {
    throw new Error(`Removing an idea returned ${glovesRemoval.status}.`);
  }
  const appItems = await connectedAppApi(token.access_token, "GET", "items");
  if (appItems.json.length !== 2 || /reserv/i.test(appItems.text)) {
    throw new Error(`The app's idea list was unexpected or exposed reservations: ${appItems.text}`);
  }
  assertions.push("app logs, edits, and removes ideas without seeing reservations");

  // OpenWish shows where each idea came from.
  await visit(page, `/wishlists/${allowedList.id}`, "Camel wool coat", []);
  await page.getByRole("button", { name: "Grid view" }).click();
  await page.getByRole("button", { name: "Grid view", pressed: true }).waitFor({ state: "visible" });
  await page.getByText("From Studio Notebook").first().waitFor({ state: "visible" });
  if (await page.getByText("From Studio Notebook").count() < 2) {
    throw new Error("Each idea the app added should show where it came from.");
  }
  await assertVisible(page, "$298.00");
  if (await page.getByText("Leather gloves").count() !== 0) {
    throw new Error("An idea the app removed is still on the list.");
  }
  const ideaGrid = page.locator(".items-grid");
  await ideaGrid.scrollIntoViewIfNeeded();
  await ideaGrid.screenshot({ path: path.join(walkthroughDirectory, "connected-app-ideas.png") });

  for (let attempt = 0; attempt < 100 && !await page.locator("#wishlist-item-dialog").isVisible(); attempt++) {
    await page.getByRole("button", { name: "Edit Camel wool coat" }).first().click();
    await page.waitForTimeout(100);
  }
  const dialog = page.getByRole("dialog", { name: "Edit item" });
  await dialog.getByText("keeps this idea in sync").waitFor({ state: "visible" }).catch(async error => {
    throw new Error(`${error.message}; Dialog: ${await page.locator("#wishlist-item-dialog").allTextContents()}; ${JSON.stringify(diagnostics)}`);
  });
  await screenshot(page, "connected-app-edit-note.png");
  if (await dialog.getByTestId("add-item-primary").count() !== 0) {
    throw new Error("An existing idea was presented as a new item.");
  }
  await dialog.getByRole("button", { name: "Save changes" }).click();
  await dialog.waitFor({ state: "detached" });
  const afterOwnerEdit = await connectedAppApi(token.access_token, "GET", "items");
  if (afterOwnerEdit.json.length !== 2 || !afterOwnerEdit.json.some(item => item.id === coat.json.id)) {
    throw new Error("Editing an app-added idea duplicated it or changed its identity.");
  }
  assertions.push("ideas show their source app, and editing one explains the sync");
  assertions.push("editing preserves the sync warning, public identity, and existing idea without duplicating it");

  await page.getByRole("link", { name: "Integrations", exact: true }).click();
  await page.getByRole("heading", { name: "Integrations", exact: true }).waitFor({ state: "visible" });
  const integrationSections = page.getByRole("navigation", { name: "Integration sections" });
  await integrationSections.getByRole("link", { name: "MCP", exact: true }).and(page.locator('[aria-current="page"]')).waitFor();
  await page.getByRole("button", { name: "Copy address", exact: true }).waitFor({ state: "visible" });
  await screenshot(page, "integrations-mcp.png");
  await integrationSections.getByRole("link", { name: "Connected apps" }).click();
  await page.getByText("Build or register an app", { exact: true }).click();
  await page.getByRole("link", { name: "Read the app developer guide" }).waitFor({ state: "visible" });
  await page.getByRole("link", { name: "Read llms.txt" }).waitFor({ state: "visible" });
  await page.getByText("Build or register an app", { exact: true }).click();
  const primaryNavigation = page.locator("#primary-navigation");
  if (await primaryNavigation.locator('a[href="Account/Manage/ConnectedApps"]').getAttribute("aria-current") !== "page" ||
      await primaryNavigation.locator('a[href="Account/Manage"]').getAttribute("aria-current") !== null) {
    throw new Error("Integrations and account navigation should not both appear active.");
  }
  await integrationSections.getByRole("link", { name: "MCP", exact: true }).click();
  await page.getByRole("button", { name: "Copy address", exact: true }).click();
  await page.getByRole("status").filter({ hasText: "Address copied." }).waitFor({ state: "visible" });
  await page.evaluate(() => {
    window.openWishOriginalCopyText = window.openWishCopyText;
    window.openWishCopyText = async () => { throw new Error("Synthetic clipboard failure"); };
  });
  await page.getByRole("button", { name: "Copy address", exact: true }).click();
  await page.getByText("Could not copy. Select the address and copy it manually.", { exact: true }).waitFor({ state: "visible" });
  await page.evaluate(() => { window.openWishCopyText = window.openWishOriginalCopyText; });
  await page.getByRole("button", { name: "Copy address", exact: true }).click();
  await page.getByText("Address copied. Paste it into your assistant.", { exact: true }).waitFor({ state: "visible" });
  await screenshot(page, "integration-assistant-setup.png", false);
  assertions.push("MCP address copy reports success and actionable clipboard failure");
  await integrationSections.getByRole("link", { name: "Connected apps" }).click();
  const connection = page.locator(".connected-app").filter({ hasText: connectedApp.name });
  await connection.locator(".connected-app-count").getByText("2", { exact: true }).waitFor({ state: "visible" });
  await connection.getByRole("link", { name: listName, exact: true }).first().waitFor({ state: "visible" });
  if (await page.locator('[data-integration-picker]').count() !== 0) {
    throw new Error("The overview must not render permission forms for every connection.");
  }
  const compactHeight = await connection.evaluate(element => element.getBoundingClientRect().height);
  if (compactHeight > 260) throw new Error(`A compact connection takes ${compactHeight}px.`);
  await screenshot(page, "connected-apps.png");
  await page.setViewportSize({ width: 390, height: 844 });
  await assertResponsiveWidths(page, [{ width: 390, height: 844 }]);
  await screenshot(page, "connected-apps-mobile.png");
  await page.evaluate(() => localStorage.setItem("theme", "dark"));
  await page.reload({ waitUntil: "domcontentloaded" });
  await screenshot(page, "connected-apps-mobile-dark.png");
  await page.evaluate(() => localStorage.setItem("theme", "light"));
  await page.reload({ waitUntil: "domcontentloaded" });
  await page.setViewportSize({ width: 1280, height: 800 });
  assertions.push("Integrations are reachable from navigation and explain app, llms.txt, and MCP setup");

  // A real large collection, not extra DOM injected into the screenshot.
  const extraLists = [];
  for (let index = 1; index <= 24; index++) {
    const response = await context.request.post(`${baseUrl}/api/wishlists`, {
      data: { name: `Collection ${String(index).padStart(2, "0")} - thoughtful gifts for family and friends`, isPrivate: true }
    });
    if (response.status() !== 201) throw new Error(`Scale wishlist creation failed: ${await response.text()}`);
    extraLists.push(await response.json());
  }
  for (let index = 1; index <= 100; index++) {
    const result = await connectedAppApi(token.access_token, "POST", "items", { name: `Notebook idea ${index}`, externalId: `scale-${index}` });
    if (result.status !== 201) throw new Error(`Scale idea creation failed: ${result.text}`);
  }
  await page.reload({ waitUntil: "domcontentloaded" });
  await connection.locator(".connected-app-count").getByText("102", { exact: true }).waitFor({ state: "visible" });
  if (await connection.evaluate(element => element.getBoundingClientRect().height) > compactHeight + 4) {
    throw new Error("A hundred more ideas inflated the connection summary.");
  }
  await connection.getByRole("link", { name: `Adjust lists for ${connectedApp.name}` }).focus();
  await page.keyboard.press("Enter");
  const picker = connection.locator("[data-integration-picker]");
  await picker.getByLabel("Find a list").waitFor({ state: "visible" });
  const connectionHeading = await connection.locator("header").boundingBox();
  const stickyHeader = await page.locator(".app-main > .top-row").boundingBox();
  if (!connectionHeading || !stickyHeader || connectionHeading.y < stickyHeader.y + stickyHeader.height) {
    throw new Error("The connection anchor placed the app heading behind the sticky header.");
  }
  const listScroller = picker.locator(".integration-picker-options");
  const dimensions = await listScroller.evaluate(element => ({ height: element.clientHeight, content: element.scrollHeight }));
  if (dimensions.height > 290 || dimensions.content <= dimensions.height) {
    throw new Error(`Large list picker is not bounded and scrollable: ${JSON.stringify(dimensions)}`);
  }
  await picker.getByLabel(listName, { exact: false }).check();
  const search = picker.getByLabel("Find a list");
  await search.fill("Collection 01");
  await search.press("Enter");
  if (!new URL(page.url()).searchParams.has("edit")) throw new Error("Searching submitted the permissions form.");
  if (await picker.locator("[data-picker-option]:visible").count() !== 1) throw new Error("List search did not narrow the options.");
  await picker.getByLabel(extraLists[0].name, { exact: false }).check();
  await connection.getByLabel("New ideas go to", { exact: true }).selectOption(extraLists[0].publicId);
  // The original checked list is hidden by search; saving must retain it.
  await connection.getByRole("button", { name: "Save permissions", exact: true }).click();
  await assertVisible(page, `Saved permissions for ${connectedApp.name}.`);
  const updated = await connectedAppApi(token.access_token, "GET", "me");
  if (updated.json.wishlists.length !== 2 ||
      !updated.json.wishlists.some(list => list.id === allowedList.id) ||
      !updated.json.wishlists.some(list => list.id === extraLists[0].publicId && list.isDefault)) {
    throw new Error(`Saving a filtered picker lost hidden access or default: ${updated.text}`);
  }
  await connection.getByRole("link", { name: `Adjust lists for ${connectedApp.name}` }).click();
  await picker.getByLabel("Find a list").fill("no matching collection");
  await picker.getByText("No matching lists.", { exact: false }).waitFor({ state: "visible" });
  const captureEditor = async fileName => {
    await connection.locator(".connected-app-lists").evaluate(element => element.scrollIntoView({ block: "start", behavior: "instant" }));
    await page.waitForTimeout(300);
    await page.screenshot({ path: path.join(walkthroughDirectory, fileName), fullPage: false });
  };
  await captureEditor("connected-apps-search-empty.png");
  await picker.getByLabel("Find a list").fill("");
  await picker.getByLabel("Selected only", { exact: true }).check();
  if (await picker.locator("[data-picker-option]:visible").count() !== 2) throw new Error("Selected-only filter did not retain both lists.");
  await picker.getByLabel(extraLists[0].name, { exact: false }).uncheck();
  if (await connection.getByLabel("New ideas go to", { exact: true }).inputValue() !== allowedList.id) {
    throw new Error("Removing the default did not switch to an allowed list.");
  }
  await connection.getByRole("link", { name: "Cancel", exact: true }).click();
  const afterCancel = await connectedAppApi(token.access_token, "GET", "me");
  if (afterCancel.json.wishlists.length !== 2) throw new Error("Cancel saved a permission edit.");

  await connection.getByRole("link", { name: `Adjust lists for ${connectedApp.name}` }).click();
  await picker.getByLabel("Find a list").waitFor({ state: "visible" });
  await captureEditor("connected-apps-editor.png");
  await page.setViewportSize({ width: 390, height: 844 });
  await assertResponsiveWidths(page, [{ width: 390, height: 844 }, { width: 900, height: 900 }]);
  await page.setViewportSize({ width: 390, height: 844 });
  await captureEditor("connected-apps-editor-mobile.png");
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.evaluate(() => localStorage.setItem("theme", "dark"));
  await page.reload({ waitUntil: "domcontentloaded" });
  await captureEditor("connected-apps-editor-dark.png");
  await page.evaluate(() => localStorage.setItem("theme", "light"));
  await page.reload({ waitUntil: "domcontentloaded" });
  assertions.push("24 extra lists and 102 ideas stay compact; search, hidden selections, selected-only, default switching and cancel work");

  // Plain HTML remains a complete access editor without browser scripting.
  const plainContext = await browser.newContext({ javaScriptEnabled: false });
  await login(plainContext, "owner", ownerEmail);
  const plainPage = await plainContext.newPage();
  await plainPage.goto(`${baseUrl}/Account/Manage/ConnectedApps?edit=${updated.json.connectionId}`);
  await plainPage.getByLabel("New ideas go to", { exact: true }).selectOption(allowedList.id);
  await plainPage.getByLabel("Manage existing items in allowed lists", { exact: true }).check();
  await plainPage.getByRole("button", { name: "Save permissions", exact: true }).click();
  const plainSaved = await connectedAppApi(token.access_token, "GET", "me");
  if (!plainSaved.json.wishlists.some(list => list.id === allowedList.id && list.isDefault)) {
    throw new Error("The static form could not save without JavaScript.");
  }
  await plainContext.close();
  assertions.push("permission editing works without JavaScript");

  await page.reload({ waitUntil: "domcontentloaded" });
  await picker.getByLabel("Find a list").waitFor({ state: "visible" });
  await picker.getByLabel(extraLists[0].name, { exact: false }).uncheck();
  const uncheckedDefault = extraLists[1].publicId;
  await connection.getByLabel("Manage existing items in allowed lists", { exact: true }).uncheck();
  // Exercise server validation with a choice the enhanced picker normally prevents.
  await connection.getByLabel("New ideas go to", { exact: true }).evaluate((select, id) => {
    Array.from(select.options).find(option => option.value === id).disabled = false;
  }, uncheckedDefault);
  await connection.getByLabel("New ideas go to", { exact: true }).selectOption(uncheckedDefault);
  await connection.getByRole("button", { name: "Save permissions", exact: true }).click();
  await assertVisible(page, "Where new ideas go must be one of the checked lists.");
  if (await connection.getByLabel("Allow all wishlists", { exact: true }).isChecked() ||
      await connection.getByLabel("Manage existing items in allowed lists", { exact: true }).isChecked() ||
      !await picker.getByLabel(listName, { exact: false }).isChecked() ||
      await connection.locator(`input[name="wishlist"][value="${uncheckedDefault}"]`).isChecked() ||
      await connection.getByLabel("New ideas go to", { exact: true }).inputValue() !== uncheckedDefault) {
    throw new Error("Permission validation discarded submitted privacy, list, or default choices.");
  }
  await connection.getByLabel("Manage existing items in allowed lists", { exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(walkthroughDirectory, "connected-app-validation-privacy.png") });
  await page.setViewportSize({ width: 390, height: 844 });
  await assertResponsiveWidths(page, [{ width: 390, height: 844 }]);
  await connection.getByLabel("Manage existing items in allowed lists", { exact: true }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: path.join(walkthroughDirectory, "connected-app-validation-privacy-mobile.png") });
  await page.setViewportSize({ width: 1280, height: 800 });
  await connection.getByLabel("New ideas go to", { exact: true }).selectOption(allowedList.id);
  assertions.push("validation retains unchecked existing-item access and the submitted list and default choices");

  await connection.getByLabel("Allow all wishlists", { exact: true }).check();
  await connection.getByLabel("New ideas go to", { exact: true }).selectOption(uncheckedDefault);
  await connection.getByRole("button", { name: "Save permissions", exact: true }).click();
  await assertVisible(page, `Saved permissions for ${connectedApp.name}.`);
  const allLists = await connectedAppApi(token.access_token, "GET", "wishlists");
  if (allLists.status !== 200 || allLists.json.length < 2 ||
      !allLists.json.some(list => list.id === uncheckedDefault && list.isDefault)) {
    throw new Error("Allow all wishlists did not expand access and permit an unchecked default on the existing token.");
  }
  await connection.getByRole("link", { name: `Adjust lists for ${connectedApp.name}` }).click();
  if (!await connection.getByLabel("Allow all wishlists", { exact: true }).isChecked() ||
      await connection.getByLabel("Manage existing items in allowed lists", { exact: true }).isChecked()) {
    throw new Error("Saved connected-app privacy choices were not retained.");
  }
  await connection.getByLabel("Allow all wishlists", { exact: true }).uncheck();
  for (const checked of await connection.locator('input[name="wishlist"]').all()) {
    await checked.uncheck();
  }
  await picker.getByLabel(listName, { exact: false }).check();
  await connection.getByLabel("Manage existing items in allowed lists", { exact: true }).check();
  await connection.getByRole("button", { name: "Save permissions", exact: true }).click();
  await assertVisible(page, `Saved permissions for ${connectedApp.name}.`);
  const restrictedLists = await connectedAppApi(token.access_token, "GET", "wishlists");
  if (restrictedLists.status !== 200 || restrictedLists.json.length !== 1 || restrictedLists.json[0].id !== allowedList.id) {
    throw new Error("Turning off all wishlists did not restore selected-list access.");
  }
  assertions.push("permission settings persist, expand all-list access, and restrict access again without replacing the token");

  // A friend cannot open the new private list the app writes to.
  const friendContext = await browser.newContext();
  await login(friendContext, "friend", friendEmail);
  const friendView = await friendContext.request.get(`${baseUrl}/api/wishlists/${allowedList.id}/items`);
  if (friendView.ok()) {
    throw new Error("A friend could read the private list a connected app created.");
  }
  await friendContext.close();
  assertions.push("a non-member cannot read the private list the app writes to");

  await connection.getByRole("link", { name: `Disconnect ${connectedApp.name}`, exact: true }).click();
  await page.getByRole("heading", { name: `Disconnect ${connectedApp.name}?` }).waitFor({ state: "visible" });
  await screenshot(page, "connected-app-disconnect.png");
  await page.getByRole("button", { name: `Disconnect ${connectedApp.name}` }).click();
  await assertVisible(page, `Disconnected ${connectedApp.name}.`);
  await screenshot(page, "connected-apps-empty.png");
  const afterDisconnect = await connectedAppApi(token.access_token, "GET", "me");
  if (afterDisconnect.status !== 401 || !afterDisconnect.wwwAuthenticate.includes("invalid_token")) {
    throw new Error(`A disconnected app could still call OpenWish: ${afterDisconnect.status}`);
  }
  await visit(page, `/wishlists/${allowedList.id}`, "Camel wool coat", []);
  await page.getByText("From Studio Notebook").first().waitFor({ state: "visible" });
  assertions.push("disconnecting revokes the token and keeps the ideas");

  if (diagnostics.browserErrors.length > 0 || diagnostics.failedResponses.length > 0) {
    throw new Error(
      `Connected app browser errors: ${diagnostics.browserErrors.join(" | ")} ` +
      `${diagnostics.failedResponses.join(" | ")}`
    );
  }
  await context.close();

  // Phone layout for the consent screen and the list with source badges.
  const mobileContext = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
  const mobilePage = await mobileContext.newPage();
  const mobileDiagnostics = monitorPage(mobilePage);
  await login(mobileContext, "owner", ownerEmail);
  await mobilePage.goto(buildAuthorizeUrl("mobile-preview", challenge), { waitUntil: "domcontentloaded" });
  await mobilePage.getByRole("heading", { name: `Connect ${connectedApp.name}` }).waitFor({ state: "visible" });
  await mobilePage.getByLabel("Find a list").waitFor({ state: "visible" });
  await mobilePage.getByLabel("Find a list").fill("Collection 24");
  if (await mobilePage.locator("[data-picker-option]:visible").count() !== 1) throw new Error("Consent search did not narrow a large collection.");
  await assertResponsiveWidths(mobilePage, [{ width: 390, height: 844 }]);
  await screenshot(mobilePage, "connect-app-consent-mobile.png");
  await mobilePage.locator("#consent-existing-items").scrollIntoViewIfNeeded();
  await mobilePage.screenshot({ path: path.join(walkthroughDirectory, "connect-app-permissions-mobile.png") });
  await visit(mobilePage, `/wishlists/${allowedList.id}`, "Camel wool coat", []);
  await mobilePage.getByRole("button", { name: "Grid view" }).click();
  await mobilePage.getByRole("button", { name: "Grid view", pressed: true }).waitFor({ state: "visible" });
  const mobileCoat = mobilePage.locator(".wishlist-item-card").filter({ hasText: "Camel wool coat" });
  await mobileCoat.getByText("From Studio Notebook").waitFor({ state: "visible" });
  await assertResponsiveWidths(mobilePage, [{ width: 390, height: 844 }]);
  await mobileCoat.scrollIntoViewIfNeeded();
  await mobilePage.waitForTimeout(300);
  await mobileCoat.screenshot({ path: path.join(walkthroughDirectory, "connected-app-ideas-mobile.png") });
  if (mobileDiagnostics.browserErrors.length > 0 || mobileDiagnostics.failedResponses.length > 0) {
    throw new Error(
      `Connected app mobile errors: ${mobileDiagnostics.browserErrors.join(" | ")} ` +
      `${mobileDiagnostics.failedResponses.join(" | ")}`
    );
  }
  await mobileContext.close();

  results.push({ scenario: "connected-app", loginStatus, assertions });
}

async function verifyAppInstall(browser, results) {
  const installPath = "/Account/Manage/InstallApp";
  const bannerSelector = '[data-app-install="banner"]';
  const accountSelector = '[data-app-install="account"]';
  const manualInstall = () => window.addEventListener("beforeinstallprompt", event => {
    event.preventDefault();
    event.stopImmediatePropagation();
  });
  const iphone = await browser.newContext({ ...devices["iPhone 13"], colorScheme: "dark" });
  try {
    await iphone.addInitScript(manualInstall);
    await login(iphone, "owner", ownerEmail);
    const page = await iphone.newPage();
    await page.goto(`${baseUrl}/Account/Manage`);
    const banner = page.locator(bannerSelector);
    await banner.locator("summary").click();
    await banner.getByText("Open as Web App", { exact: true }).waitFor();
    await screenshot(page, "app-install-mobile.png");
    await banner.getByRole("button", { name: "Not now" }).click();
    await banner.waitFor({ state: "hidden" });
    await page.reload();
    await banner.waitFor({ state: "hidden" });

    const menu = page.getByRole("navigation", { name: "Account settings" });
    await menu.getByRole("link", { name: "Install as app" }).click();
    await page.waitForURL(`**${installPath}`);
    await menu.getByRole("link", { name: "Install as app" }).and(menu.locator('[aria-current="page"]')).waitFor();
    await page.locator(accountSelector).getByText("Add to Home Screen", { exact: true }).waitFor();
    await assertResponsiveWidths(page, [{ width: 320, height: 680 }, { width: 390, height: 844 }]);

    await page.addInitScript(() => Object.defineProperty(navigator, "standalone", { value: true }));
    await page.reload();
    await page.locator(accountSelector).getByText("OpenWish is installed.").waitFor();
    await page.locator(accountSelector).getByText("Add to Home Screen", { exact: true }).waitFor({ state: "hidden" });
  } finally {
    await iphone.close();
  }

  const desktop = await browser.newContext({ viewport: { width: 1440, height: 1000 }, colorScheme: "light" });
  try {
    await desktop.addInitScript(manualInstall);
    const page = await desktop.newPage();
    await page.goto(`${baseUrl}/`);
    if (await page.title() !== "OpenWish") {
      throw new Error("The homepage title should name a saved shortcut OpenWish.");
    }
    const manifestUrl = new URL(await page.locator('link[rel="manifest"]').getAttribute("href"), page.url());
    const manifestResponse = await desktop.request.get(manifestUrl.href);
    const manifest = await manifestResponse.json();
    const iconUrl = new URL(await page.locator('link[rel="icon"][type="image/png"]').getAttribute("href"), page.url());
    const icon = manifest.icons.find(icon => icon.purpose === "any" && icon.sizes === "192x192");
    if (manifest.name !== "OpenWish" || manifest.short_name !== await page.title() || !icon) {
      throw new Error("The installed app and homepage shortcut should share the OpenWish name.");
    }
    const [shortcutIcon, appIcon] = await Promise.all([
      desktop.request.get(iconUrl.href),
      desktop.request.get(new URL(icon.src, manifestUrl).href)
    ]);
    if (!shortcutIcon.ok() || !appIcon.ok() || shortcutIcon.headers()["content-type"] !== "image/png" ||
        !(await shortcutIcon.body()).equals(await appIcon.body())) {
      throw new Error("The homepage favicon should serve the same PNG artwork as the app icon.");
    }
    await login(desktop, "owner", ownerEmail);
    await page.goto(`${baseUrl}/Account/Manage`);
    await page.setViewportSize({ width: 390, height: 844 });
    await page.locator(bannerSelector).waitFor({ state: "hidden" });
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.getByRole("navigation", { name: "Account settings" }).getByRole("link", { name: "Install as app" }).click();
    await page.waitForURL(`**${installPath}`);
    await page.locator(accountSelector).getByText("Open your browser's menu", { exact: false }).waitFor();
    await screenshot(page, "app-install-desktop.png");
    await assertResponsiveWidths(page, [{ width: 768, height: 900 }]);
  } finally {
    await desktop.close();
  }

  const android = await browser.newContext({ ...devices["Pixel 7"] });
  try {
    await login(android, "owner", ownerEmail);
    const page = await android.newPage();
    await page.goto(`${baseUrl}/Account/Manage`);
    await page.addInitScript(() => window.addEventListener("beforeinstallprompt", event => {
      if (event.isTrusted) {
        event.preventDefault();
        event.stopImmediatePropagation();
      }
    }));
    await page.reload();
    const offerInstall = () => page.evaluate(() => {
      const event = new Event("beforeinstallprompt", { cancelable: true });
      event.prompt = () => {
        window.installPromptCalls = (window.installPromptCalls ?? 0) + 1;
      };
      event.userChoice = Promise.resolve({ outcome: "dismissed" });
      window.dispatchEvent(event);
      if (!event.defaultPrevented) throw new Error("The install offer wasn't captured.");
    });
    await offerInstall();
    const banner = page.locator(bannerSelector);
    await banner.getByRole("button", { name: "Install as app" }).click();
    await banner.waitFor({ state: "hidden" });
    await page.reload();
    await offerInstall();
    await banner.waitFor({ state: "hidden" });
    await page.getByRole("navigation", { name: "Account settings" }).getByRole("link", { name: "Install as app" }).click();
    await page.waitForURL(`**${installPath}`);
    await offerInstall();
    const account = page.locator(accountSelector);
    await account.getByRole("button", { name: "Install as app" }).click();
    await page.waitForFunction(() => window.installPromptCalls === 1);
  } finally {
    await android.close();
  }
  const gecko = await firefox.launch();
  try {
    const page = await gecko.newPage();
    await page.goto(`${baseUrl}/`);
    const fallback = page.locator('link[rel="icon"][type="image/x-icon"]');
    if (await page.title() !== "OpenWish" || await fallback.getAttribute("href") !== "/favicon.ico") {
      throw new Error("Firefox did not receive the OpenWish title and root favicon link.");
    }
    const response = await page.request.get(`${baseUrl}/favicon.ico`);
    if (!response.ok() || !/^image\/(?:x-icon|vnd\.microsoft\.icon)(?:;|$)/.test(response.headers()["content-type"] ?? "")) {
      throw new Error("The root favicon did not serve an ICO image.");
    }
    const ico = await response.body();
    const entries = ico.readUInt16LE(4);
    const sizes = Array.from({ length: entries }, (_, index) => {
      const offset = 6 + index * 16;
      return `${ico[offset] || 256}x${ico[offset + 1] || 256}`;
    });
    const declaredSizes = (await fallback.getAttribute("sizes")).split(/\s+/);
    if (ico.readUInt32LE(0) !== 0x00010000 || sizes.length !== declaredSizes.length ||
        !declaredSizes.every(size => sizes.includes(size))) {
      throw new Error("The root favicon does not contain its declared icon sizes.");
    }
    const width = await page.evaluate(async () => {
      const icon = new Image();
      icon.src = "/favicon.ico";
      await icon.decode();
      return icon.naturalWidth;
    });
    if (width !== 192) throw new Error(`Firefox decoded an unexpected favicon width: ${width}.`);
  } finally {
    await gecko.close();
  }
  results.push({ scenario: "app-install", assertions: [
    "installed apps and homepage shortcuts share the OpenWish name and icon",
    "Firefox can decode the multi-size root favicon advertised for browser shortcuts",
    "iPhone Home Screen instructions, persistent dismissal, and standalone mode",
    "Account install tab remains available after dismissal; narrow desktop windows are not prompted",
    "the native install offer is invoked from both the Android banner and Account settings"
  ] });
}

async function verifyPageSections(browser, manifest, results) {
  const context = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
  const page = await context.newPage();
  const loginStatus = await login(context, "owner", ownerEmail);
  try {
    await page.goto(`${baseUrl}/friends`, { waitUntil: "domcontentloaded" });
    const menu = page.getByRole("navigation", { name: "Friends sections" });
    const invitations = menu.getByRole("link", { name: "Invite friends" });
    const email = page.getByLabel("Email addresses");
    await page.locator('nav[aria-label="Friends sections"]:not([data-enhance-nav])')
      .locator('[aria-current="page"]').filter({ hasText: "My friends" }).waitFor({ state: "visible" });
    await email.waitFor({ state: "hidden" });
    await invitations.focus();
    await page.keyboard.press("Enter");
    await page.waitForURL("**/friends?section=invite");
    await invitations.and(menu.locator('[aria-current="page"]')).waitFor();
    await page.waitForFunction(() => !document.querySelector('.page-sections-menu')?.hasAttribute("data-enhance-nav"));
    await email.fill("draft@example.com");
    await menu.getByRole("link", { name: "Circles" }).click();
    await email.waitFor({ state: "hidden" });
    await page.goBack();
    await email.waitFor({ state: "visible" });
    if (await email.inputValue() !== "draft@example.com") {
      throw new Error("Switching friend sections lost an unsent invitation.");
    }
    await screenshot(page, "friends-sections-desktop.png");
    await assertResponsiveWidths(page, [
      { width: 320, height: 568 },
      { width: 768, height: 680 },
      { width: 1024, height: 768 }
    ]);
    await page.setViewportSize({ width: 390, height: 844 });
    await assertMinimumTouchTarget(invitations, "Mobile section link");
    await screenshot(page, "friends-sections-mobile.png");

    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto(`${baseUrl}/events/${manifest.eventPublicId}`, { waitUntil: "domcontentloaded" });
    const exchangeMenu = page.getByRole("navigation", { name: "Event sections" });
    await exchangeMenu.locator('[aria-current="page"]').filter({ hasText: "My match" }).waitFor();
    await page.locator(".gift-match-name").waitFor({ state: "visible" });
    await page.locator(".event-wishlist-manager").waitFor({ state: "hidden" });
    if (await exchangeMenu.getByRole("link", { name: "Run again", exact: true }).count() ||
        await page.getByTestId("run-again").count()) {
      throw new Error("An upcoming exchange offered to run again after its draw.");
    }
    await screenshot(page, "exchange-sections-desktop.png");
    await page.waitForFunction(() => !document.querySelector('[aria-label="Event sections"]')?.hasAttribute("data-enhance-nav"));
    for (const viewport of [
      { width: 320, height: 568 },
      { width: 390, height: 844 },
      { width: 768, height: 900 },
      { width: 900, height: 900 },
      { width: 1024, height: 768 }
    ]) {
      await page.setViewportSize(viewport);
      const dimensions = await page.evaluate(() => ({
        viewport: document.documentElement.clientWidth,
        content: document.documentElement.scrollWidth
      }));
      if (dimensions.content > dimensions.viewport) {
        throw new Error(
          `Exchange sections overflowed at ${viewport.width}px: ` +
          `${dimensions.content}px content in a ${dimensions.viewport}px viewport.`
        );
      }
      const brokenWords = await exchangeMenu.locator("a > span").evaluateAll(labels =>
        labels.flatMap(label => [...label.childNodes].flatMap(node => {
          if (node.nodeType !== Node.TEXT_NODE) return [];
          const text = node.textContent ?? "";
          return [...text.matchAll(/\S+/g)].flatMap(match => {
            const range = document.createRange();
            range.setStart(node, match.index);
            range.setEnd(node, match.index + match[0].length);
            return range.getClientRects().length > 1 ? [`${text.trim()}: ${match[0]}`] : [];
          });
        }))
      );
      if (brokenWords.length) {
        throw new Error(`Exchange section labels broke words at ${viewport.width}px: ${brokenWords.join(", ")}.`);
      }
      if (viewport.width === 320 || viewport.width === 390) {
        const rowCount = await exchangeMenu.locator("a").evaluateAll(links =>
          new Set(links.map(link => Math.round(link.getBoundingClientRect().top))).size
        );
        const maximumRows = viewport.width === 320 ? 4 : 3;
        if (rowCount > maximumRows) {
          throw new Error(`Exchange sections used ${rowCount} rows at ${viewport.width}px; expected at most ${maximumRows}.`);
        }
        for (const link of await exchangeMenu.getByRole("link").all()) {
          await assertMinimumTouchTarget(link, "Mobile exchange section link");
        }
      }
      if (viewport.width === 320 || viewport.width === 900) {
        await screenshot(page, `exchange-sections-${viewport.width}.png`, false, false, '[aria-label="Event sections"]');
      }
    }
    await page.setViewportSize({ width: 390, height: 844 });
    await assertNoHorizontalScroll(page, "exchange sections");
    await screenshot(page, "exchange-sections-mobile.png");
    await exchangeMenu.getByRole("link", { name: "Wishlists", exact: true }).click();
    await page.locator(".event-wishlist-manager").waitFor({ state: "visible" });
    await page.locator(".gift-match").waitFor({ state: "hidden" });
    await page.reload();
    await exchangeMenu.locator('[aria-current="page"]').filter({ hasText: "Wishlists" }).waitFor();
    await page.locator(".event-wishlist-manager").waitFor({ state: "visible" });

    await page.goto(`${baseUrl}/events/${manifest.eventPublicId}?section=run-again`, { waitUntil: "domcontentloaded" });
    await exchangeMenu.locator('[aria-current="page"]').filter({ hasText: "My match" }).waitFor();
    if (await page.getByTestId("run-again").count()) {
      throw new Error("A direct link exposed Run again before the event elapsed.");
    }

    let now = new Date();
    let utcMidnight = Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate());
    const untilNextDay = utcMidnight + 86_400_000 - now.getTime();
    if (untilNextDay < 60_000) {
      await page.waitForTimeout(untilNextDay + 1_000);
      now = new Date();
      utcMidnight = Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate());
    }
    const eventToday = new Date(utcMidnight);
    const createdResponse = await context.request.post(`${baseUrl}/api/events`, {
      data: { name: "Today section test", date: eventToday.toISOString(), isGiftExchange: false, eventUsers: [] }
    });
    if (!createdResponse.ok()) {
      throw new Error(`Creating today's event returned ${createdResponse.status()}.`);
    }
    const todayEvent = await createdResponse.json();
    await page.goto(`${baseUrl}/events/${todayEvent.publicId}?section=run-again`, { waitUntil: "domcontentloaded" });
    const todayMenu = page.getByRole("navigation", { name: "Event sections" });
    await todayMenu.locator('[aria-current="page"]').filter({ hasText: "Invitations" }).waitFor();
    if (await todayMenu.getByRole("link", { name: "Run again", exact: true }).count() ||
        await page.getByTestId("run-again").count()) {
      throw new Error("Run again appeared before the event day had passed.");
    }
    const deleteResponse = await context.request.delete(`${baseUrl}/api/events/${todayEvent.publicId}`);
    if (!deleteResponse.ok()) {
      throw new Error(`Deleting today's test event returned ${deleteResponse.status()}.`);
    }
  } finally {
    await context.close();
  }
  results.push({ scenario: "section-navigation", loginStatus, assertions: [
    "keyboard navigation, browser history and reload select the requested panel",
    "hidden forms stay out of view and unsent drafts survive section switches",
    "Friends and exchanges fit desktop, tablet and mobile with compact, word-safe navigation and touch targets",
    "Run again is hidden for future and today events, even after a draw or through a direct link"
  ] });
}

async function verifyUkrainianLocalization(browser, manifest, results) {
  for (const mobile of [false, true]) {
    const context = await browser.newContext({ ...(mobile ? devices["iPhone 13"] : {}), locale: "uk-UA" });
    try {
      const page = await context.newPage();
      await page.goto(`${baseUrl}/Account/Register?email=family%40example.test#`);
      await page.getByRole("button", { name: "Створити обліковий запис", exact: true }).waitFor();
      if (await page.locator("html").getAttribute("lang") !== "uk") throw new Error("Ukrainian browser culture was not detected.");
      const selectLanguage = async culture => {
        const toggle = page.locator(".navbar-toggler");
        if (await toggle.isVisible() && !(await toggle.isChecked())) await toggle.check();
        const settings = page.locator("[data-settings-pane]");
        if (!(await settings.evaluate(pane => pane.open))) {
          await settings.locator("summary").click();
        }
        const switcher = settings.locator("[data-language-switcher]");
        const pendingChoice = await switcher.locator("select").evaluate(select =>
          !select.options[select.selectedIndex].defaultSelected);
        if (!pendingChoice && await switcher.locator("button").isVisible()) {
          throw new Error("The language apply button was visible before a different language was chosen.");
        }
        await switcher.locator("select").selectOption(culture);
        await switcher.locator("button").waitFor({ state: "visible" });
        return switcher.locator("button");
      };
      const switchLanguage = async (culture, language) => {
        const url = page.url();
        await (await selectLanguage(culture)).click();
        // The guest page removes the access fragment after it initializes on the new document.
        await page.waitForFunction(
          expected => document.documentElement.lang === expected.language && location.href === expected.url,
          { language, url }
        );
      };

      await switchLanguage("en-US", "en");
      await page.getByRole("button", { name: "Create account", exact: true }).waitFor();
      await page.screenshot({ path: path.join(evidenceDirectory, `language-switch-${mobile ? "mobile" : "desktop"}.png`) });
      await page.reload();
      await page.getByRole("button", { name: "Create account", exact: true }).waitFor();
      await switchLanguage("uk-UA", "uk");

      if (!mobile) {
        const confirmation = `${baseUrl}/Account/ResendEmailConfirmation`;
        await page.goto(confirmation);
        await page.locator('input[type="email"]').fill("no-account@example.test");
        await Promise.all([
          page.waitForResponse(response => response.url() === confirmation && response.request().method() === "POST"),
          page.locator('.auth-card button[type="submit"]').click()
        ]);
        const nextDocument = page.waitForRequest(request => request.isNavigationRequest() && request.url() === confirmation);
        await switchLanguage("en-US", "en");
        if ((await nextDocument).method() !== "GET") {
          throw new Error("Changing language resubmitted the confirmation form.");
        }
        await switchLanguage("uk-UA", "uk");
      }

      const invitationFragment = `#access=${"A".repeat(64)}`;
      for (const route of ["Login", "Register"]) {
        const invitation = `${baseUrl}/Account/${route}?returnUrl=%2F${invitationFragment}`;
        await page.goto(invitation);
        const guestChoice = page.locator("[data-guest-access-choice] a");
        await guestChoice.waitFor();
        await page.route("**/language", request => request.fulfill({ status: 503 }));
        const saveLanguage = await selectLanguage("en-US");
        const fallback = page.waitForRequest(
          request => request.url() === `${baseUrl}/language` && request.isNavigationRequest(),
          { timeout: 1000 }
        ).then(() => true, error => {
          if (error.name !== "TimeoutError") throw error;
          return false;
        });
        await Promise.all([
          page.waitForResponse(response => response.url() === `${baseUrl}/language` && response.status() === 503),
          saveLanguage.click()
        ]);
        if (await fallback || page.url() !== invitation ||
            await guestChoice.getAttribute("href") !== `/guest${invitationFragment}`) {
          throw new Error(`The guest option was lost after a failed language save on ${route}.`);
        }
        await page.unroute("**/language");
        await switchLanguage("en-US", "en");
        await guestChoice.waitFor();
        await switchLanguage("uk-UA", "uk");
      }

      await page.goto(`${baseUrl}/guest#access=${"A".repeat(64)}`);
      const guestAccess = page.locator("[data-guest-access]");
      await guestAccess.waitFor();
      await switchLanguage("en-US", "en");
      await guestAccess.waitFor();
      await switchLanguage("uk-UA", "uk");

      await login(context, "owner", ownerEmail);
      if (mobile) {
        await page.setViewportSize({ width: 320, height: 844 });
        for (const route of ["/wishlists", "/events"]) {
          await page.goto(`${baseUrl}${route}`);
          const tabs = page.getByRole("tab");
          await tabs.first().waitFor();
          await page.evaluate(() => document.fonts.ready);
          await assertNoHorizontalScroll(page, `Ukrainian ${route} tabs`);
          for (const tab of await tabs.all()) {
            await assertMinimumTouchTarget(tab, `Ukrainian ${route} tab`);
            if (await tab.evaluate(el => el.scrollWidth > el.clientWidth + 1)) {
              throw new Error(`Ukrainian ${route} tab label does not fit.`);
            }
          }
        }
      }
      await page.goto(`${baseUrl}/wishlists/${manifest.wishlistPublicId}?section=items`);
      await page.getByRole("heading", { level: 1, name: "Family Gift Ideas", exact: true }).waitFor();
      await page.getByText("Скопіювати посилання", { exact: true }).first().waitFor({ state: "attached" });
      await page.screenshot({ path: path.join(evidenceDirectory, `ukrainian-${mobile ? "mobile" : "desktop"}.png`), fullPage: true });

      await page.locator("#download-wishlist-csv:enabled").waitFor();
      await assertNoHorizontalScroll(page, "Ukrainian wishlist tools");
      await page.locator("#add-wishlist-item").click();
      await page.getByRole("dialog", { name: "Додати ідею", exact: true }).waitFor();
      if (mobile) {
        const toggle = page.locator(".add-split-toggle");
        await toggle.click();
        await page.getByTestId("add-item-alternate").waitFor();
        await page.locator("[data-split-action]").evaluate(element =>
          Promise.all(element.getAnimations({ subtree: true }).map(animation => animation.finished)));
        for (const button of await page.locator(".add-split button:visible").all()) {
          await assertMinimumTouchTarget(button, "Ukrainian add-item action");
          if (await button.evaluate(el => el.getBoundingClientRect().right > innerWidth ||
              el.getBoundingClientRect().left < 0 || el.scrollWidth > el.clientWidth + 1)) {
            throw new Error("Ukrainian split add action is clipped.");
          }
        }
        await toggle.click();
        await page.getByTestId("add-item-alternate").waitFor({ state: "detached" });
        await page.setViewportSize(devices["iPhone 13"].viewport);
      }
      await page.keyboard.press("Escape");
      await switchLanguage("en-US", "en");
      await page.getByText("Copy link", { exact: true }).first().waitFor({ state: "attached" });
      await page.reload();
      const navigationToggle = page.locator(".navbar-toggler");
      if (await navigationToggle.isVisible() && !(await navigationToggle.isChecked())) await navigationToggle.check();
      const accountMenu = page.locator("[data-settings-pane]");
      if (!(await accountMenu.evaluate(pane => pane.open))) await accountMenu.locator("summary").click();
      const logOut = accountMenu.getByRole("button", { name: "Log out", exact: true });
      await logOut.scrollIntoViewIfNeeded();
      await page.evaluate(() => Promise.all(document.getAnimations().filter(animation => animation instanceof CSSTransition).map(animation => animation.finished)));
      await page.screenshot({ path: path.join(evidenceDirectory, `account-menu-${mobile ? "mobile" : "desktop"}.png`) });
      await page.evaluate(() => document.body.click());
      if (await accountMenu.evaluate(pane => pane.open)) throw new Error("Clicking outside the account menu did not close it.");
      const accountSummary = accountMenu.locator("summary");
      await accountSummary.focus();
      await page.keyboard.press("Enter");
      if (!(await accountMenu.evaluate(pane => pane.open))) throw new Error("Enter did not open the account menu.");
      await accountMenu.getByRole("link", { name: "Account settings", exact: true }).focus();
      await page.keyboard.press("Escape");
      if (await accountMenu.evaluate(pane => pane.open)) throw new Error("Escape did not close the account menu.");
      if (!(await accountSummary.evaluate(element => element === document.activeElement))) {
        throw new Error("Closing the account menu with Escape did not return focus to its button.");
      }
      await page.keyboard.press("Enter");
      await page.keyboard.press("Shift+Tab");
      if (await accountMenu.evaluate(pane => pane.contains(document.activeElement))) {
        throw new Error("Shift+Tab did not move focus out of the account menu.");
      }
      await page.keyboard.press("Escape");
      if (await accountMenu.evaluate(pane => pane.open)) {
        throw new Error("Escape did not close the account menu after focus left it.");
      }
    } finally {
      await context.close();
    }
  }
  results.push({ scenario: "ukrainian-localization", assertions: [
    "browser language sets the first render, and the selected language wins after reload",
    "language selection applies immediately without losing an empty URL fragment",
    "language selection preserves the private guest link and survives signing in on desktop and mobile",
    "language changes use a fresh GET after an account POST, and failed saves preserve guest options",
    "wishlist editing stays localized after the interactive circuit connects",
    "account, language, theme and log out share one compact bottom flyout that opens by keyboard and closes with Escape or an outside click"
  ] });
}

async function verifyPublicWishlist(browser, results) {
  const owner = await browser.newContext({ locale: "en-US", viewport: { width: 1280, height: 900 } });
  const guest = await browser.newContext({ ...devices["iPhone 13"], locale: "en-US" });
  const otherGuest = await browser.newContext({ locale: "en-US" });
  try {
    await login(owner, "owner", ownerEmail);
    const settings = await owner.newPage();
    await settings.goto(`${baseUrl}/wishlists/new`);
    const create = settings.locator('.new-wishlist-form button[type="submit"]:enabled');
    await create.waitFor();
    await settings.locator("#name").fill("Public birthday picks");
    await settings.locator('label').filter({ has: settings.locator('input[value="public-by-link"]') }).click();
    const reservations = settings.locator("#allow-guest-reservations");
    const purchases = settings.locator("#allow-guest-purchases");
    await purchases.waitFor();
    if (!(await purchases.isDisabled()) || await reservations.isChecked()) {
      throw new Error("Guest actions should start turned off.");
    }
    await reservations.check();
    await purchases.check();
    await create.click();
    await settings.waitForURL(/\/wishlists\/[^/]+\/items\/new/);
    const wishlistId = new URL(settings.url()).pathname.split("/")[2];

    for (const data of [{ name: "Ceramic bowl" }, { name: "Private notebook", isPrivate: true }]) {
      const response = await owner.request.post(`${baseUrl}/api/wishlists/${wishlistId}/items`, { data });
      if (!response.ok()) {
        throw new Error(`Creating a gift idea returned ${response.status()}.`);
      }
    }

    await settings.goto(`${baseUrl}/wishlists/${wishlistId}/manage?section=sharing`);
    const link = await settings.locator("#public-wishlist-link").inputValue();
    const shopper = await guest.newPage();
    await shopper.goto(link);
    await shopper.getByRole("heading", { name: "Ceramic bowl" }).waitFor();
    if (await shopper.getByText("Private notebook").count() || await shopper.locator("[data-shopping-status]").count()) {
      throw new Error("The shared landing exposed hidden information.");
    }

    await shopper.getByRole("button", { name: "Show shopping status" }).click();
    await shopper.getByRole("textbox", { name: "First name or nickname" }).fill("Morgan");
    await shopper.getByRole("button", { name: /Reserve gift.*Ceramic bowl/ }).click();
    await shopper.locator('[data-shopping-status="reserved"]').getByText("By you").waitFor();
    await shopper.getByRole("button", { name: /Mark as bought.*Ceramic bowl/ }).click();
    await shopper.locator('[data-shopping-status="bought"]').waitFor();
    await shopper.locator('[data-shopping-status="bought"]').scrollIntoViewIfNeeded();
    await shopper.screenshot({ path: path.join(evidenceDirectory, "public-wishlist-mobile.png") });

    const other = await otherGuest.newPage();
    await other.goto(link);
    if (await other.getByText("Morgan").count() || await other.locator("[data-shopping-status]").count()) {
      throw new Error("A fresh visit revealed shopping details.");
    }
    await other.getByRole("button", { name: "Show shopping status" }).click();
    await other.locator('[data-shopping-status="bought"]').getByText("Morgan").waitFor();

    const [preview] = await Promise.all([
      owner.waitForEvent("page"),
      settings.locator(`a[href="${link}"]`).click()
    ]);
    await preview.getByText("You’re viewing the public version of your list.").waitFor();
    if (await preview.locator("[data-shopping-status]").count() || await preview.getByRole("button", { name: "Show shopping status" }).count()) {
      throw new Error("The signed-in owner could view shopping details.");
    }
    await preview.screenshot({ path: path.join(evidenceDirectory, "public-wishlist-preview.png") });

    await shopper.reload();
    await shopper.getByRole("button", { name: "Show shopping status" }).click();
    await shopper.getByRole("button", { name: /Undo bought status.*Ceramic bowl/ }).click();
    await shopper.getByRole("button", { name: /Cancel reservation.*Ceramic bowl/ }).click();
    await shopper.getByRole("alertdialog").getByRole("button", { name: "Keep reservation" }).waitFor();
    await shopper.getByRole("button", { name: /Release reservation.*Ceramic bowl/ }).click();
    await shopper.getByRole("button", { name: /Reserve gift.*Ceramic bowl/ }).waitFor();
    await shopper.getByRole("status").filter({ hasText: "Reservation released." }).waitFor({ state: "attached" });
  } finally {
    await owner.close();
    await guest.close();
    await otherGuest.close();
  }
  results.push({ scenario: "public-wishlist", assertions: [
    "owners can create a public wishlist with independent guest action settings and preview its link",
    "fresh opens and owner previews keep gift status hidden while shoppers can opt in",
    "mobile guests can reserve, mark as bought, undo, and cancel with the same browser"
  ] });
}

await fs.mkdir(evidenceDirectory, { recursive: true });
await fs.mkdir(walkthroughDirectory, { recursive: true });

const baseOrigin = new URL(baseUrl).origin;
const browserArgs = baseOrigin.startsWith("http://")
  ? [`--unsafely-treat-insecure-origin-as-secure=${baseOrigin}`]
  : [];
// Full headless honors the secure-origin override; Playwright's headless shell does not.
const browser = await chromium.launch({
  headless: false,
  args: [...browserArgs, "--headless=new"]
});
const results = [];

try {
  const readinessContext = await browser.newContext();
  await waitUntilReady(readinessContext.request);
  await readinessContext.close();

  const seedContext = await browser.newContext();
  await login(seedContext, "owner", ownerEmail);
  const seedResponse = await seedContext.request.post(`${baseUrl}/auth/dev-seed`);
  if (!seedResponse.ok()) {
    throw new Error(`Development data seed failed with ${seedResponse.status()}: ${await seedResponse.text()}`);
  }
  const manifest = await seedResponse.json();
  await seedContext.close();

  for (const [key, expectedValue] of Object.entries(expectedManifest)) {
    if (manifest[key] !== expectedValue) {
      throw new Error(`Seed manifest '${key}' was '${manifest[key]}', expected '${expectedValue}'.`);
    }
  }

  const selectedScenario = process.env.OPENWISH_BROWSER_SCENARIO;
  const shard = process.env.OPENWISH_BROWSER_SHARD;
  if (selectedScenario && !["connected-app", "family-exchange", "first-match", "account-free-guests", "ukrainian-localization", "public-wishlist"].includes(selectedScenario)) {
    throw new Error(`Unknown browser scenario: ${selectedScenario}`);
  }
  if (shard && !["core", "independent"].includes(shard)) {
    throw new Error(`Unknown browser shard: ${shard}`);
  }
  if (shard && selectedScenario) {
    throw new Error("OPENWISH_BROWSER_SHARD and OPENWISH_BROWSER_SCENARIO cannot be combined.");
  }
  if (!selectedScenario && shard !== "core") {
    results.push(await runJourney("responsive-sweep", () => verifyResponsiveSweep(browser, { baseUrl, manifest, outputDirectory: evidenceDirectory })));
    await runJourney("ukrainian-localization", () => verifyUkrainianLocalization(browser, manifest, results));
    await runJourney("public-wishlist", () => verifyPublicWishlist(browser, results));
    if (!shard) {
      // CI runs the shards on separate stacks; locally, let the per-IP sign-in
      // rate-limit window reset so the core shard starts from the same state.
      await new Promise(resolve => setTimeout(resolve, 61_000));
    }
  }
  if (!selectedScenario && shard !== "independent") {
    await runJourney("app-install", () => verifyAppInstall(browser, results));
    await runJourney("section-navigation", () => verifyPageSections(browser, manifest, results));
    await runJourney("development-login", () => verifyDevelopmentLoginJourney(browser, results));
    await runJourney("external-login", () => verifyExternalLogin(browser, results));
    const securityFixture = await runJourney("owner-desktop", () => verifyOwnerJourney(browser, manifest, results));
    await runJourney("product-capture", () => verifyProductCaptureJourney(browser, results));
    await runJourney("guest-collaboration", () => verifyGuestJourney(browser, manifest, securityFixture, results));
    await runJourney("friend-gift-exchange", () => verifyFriendJourney(browser, manifest, results));
  }
  if (!selectedScenario && shard !== "core") {
    await runJourney("feature-day-outcomes", () => verifyFeatureDayJourney(browser, manifest, results));
    await runJourney("occasions-outcomes", () => verifyOccasionsJourney(browser, manifest, results));
    await runJourney("occasion-reminders", () => verifyOccasionRemindersJourney(browser, manifest, results));
  }
  if (!selectedScenario && shard !== "independent") {
    await runJourney("owner-mobile", () => verifyMobileJourney(browser, manifest, results));
    await runJourney("friend-circles", () => verifyCirclesJourney(browser, manifest, results));
    await runJourney("data-portability", () => verifyDataPortabilityJourney(browser, results));
    await runJourney("match-without-wishlist", () => verifyUnsharedMatchWishlist(browser, manifest, results));
  }
  if (!selectedScenario && shard !== "core") {
    await runJourney("family-exchange", () => verifyFamilyExchangeJourney(browser, results));
    await runJourney("registration-and-first-match", () => verifyFirstMatchOpening(browser, results));
    await runJourney("account-free-guests", () => verifyAccountFreeGuests(browser, results));
  }
  if (selectedScenario === "public-wishlist") {
    await runJourney("public-wishlist", () => verifyPublicWishlist(browser, results));
  } else if (selectedScenario === "ukrainian-localization") {
    await runJourney("ukrainian-localization", () => verifyUkrainianLocalization(browser, manifest, results));
  } else if (selectedScenario === "account-free-guests") {
    await runJourney("account-free-guests", () => verifyAccountFreeGuests(browser, results));
  } else if (selectedScenario === "first-match") {
    await runJourney("registration-and-first-match", () => verifyFirstMatchOpening(browser, results));
  } else if (selectedScenario === "family-exchange") {
    await runJourney("family-exchange", () => verifyFamilyExchangeJourney(browser, results));
  } else if (shard !== "core") {
    await runJourney("connected-app", () => verifyConnectedAppJourney(browser, results));
  }

  await fs.writeFile(
    path.join(evidenceDirectory, "openwish-e2e-result.json"),
    `${JSON.stringify({ passed: true, baseUrl, manifest, scenarios: results }, null, 2)}\n`
  );
} catch (error) {
  await fs.writeFile(
    path.join(evidenceDirectory, "openwish-e2e-result.json"),
    `${JSON.stringify({ passed: false, baseUrl, error: error.message, scenarios: results }, null, 2)}\n`
  );
  throw error;
} finally {
  await browser.close();
}
