import streamDeck from "@elgato/streamdeck";

import { DialBrightness, DialDim, DialSdr, Prayer, ShowPopup, SwitchAudio, ToggleAutoHdr, ToggleCouchMode, ToggleGopher, ToggleHdr, ToggleMorningMode } from "./actions";
import { BringAppsBack, MoveAllApps, MoveApps } from "./move-apps-action";

// Stream Deck 6.5–7.0 does not support the message IDs used by SDK 3's default settings flow.
streamDeck.settings.useLegacySettingsBehavior = true;

streamDeck.actions.registerAction(new ShowPopup());
streamDeck.actions.registerAction(new MoveAllApps());
streamDeck.actions.registerAction(new MoveApps());
streamDeck.actions.registerAction(new BringAppsBack());
streamDeck.actions.registerAction(new ToggleGopher());
streamDeck.actions.registerAction(new SwitchAudio());
streamDeck.actions.registerAction(new Prayer());
streamDeck.actions.registerAction(new ToggleHdr());
streamDeck.actions.registerAction(new ToggleAutoHdr());
streamDeck.actions.registerAction(new ToggleCouchMode());
streamDeck.actions.registerAction(new ToggleMorningMode());
streamDeck.actions.registerAction(new DialBrightness());
streamDeck.actions.registerAction(new DialSdr());
streamDeck.actions.registerAction(new DialDim());

streamDeck.connect();
