import { createContext, useContext, useEffect, useMemo, useState } from "react";
import { getTeamName } from "./agentApi.js";

export const DEFAULT_TEAM_TITLE = "AI Team workflow";
export const MAX_TEAM_NAME_LENGTH = 100;

export const pageTitle = (teamName) => `DarkAIFactory - ${teamName || DEFAULT_TEAM_TITLE}`;

const TeamNameContext = createContext({ teamName: "", title: pageTitle(""), setTeamName: () => {} });

// Loads the team name once and keeps the browser tab title in sync. The name is always rendered
// as text (React escaping, document.title), never as HTML.
export function TeamNameProvider({ children }) {
  const [teamName, setTeamName] = useState("");

  useEffect(() => {
    let cancelled = false;
    getTeamName()
      .then((body) => {
        if (!cancelled) setTeamName(typeof body?.teamName === "string" ? body.teamName : "");
      })
      .catch(() => {
        // keep the default title
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const value = useMemo(() => ({ teamName, title: pageTitle(teamName), setTeamName }), [teamName]);

  useEffect(() => {
    document.title = value.title;
  }, [value.title]);

  return <TeamNameContext.Provider value={value}>{children}</TeamNameContext.Provider>;
}

export const useTeamName = () => useContext(TeamNameContext);
