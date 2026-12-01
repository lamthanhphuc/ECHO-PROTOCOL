"use client";

import { useEffect } from "react";

export function LoginBackToHome() {
  useEffect(() => {
    const loginUrl = window.location.href;
    if (!window.history.state?.loginBackToHome) {
      const loginState = window.history.state;
      window.history.replaceState({ loginLandingEntry: true }, "", "/");
      window.history.pushState({ ...loginState, loginBackToHome: true }, "", loginUrl);
    }
    const goHome = (event: PopStateEvent) => {
      if (event.state?.loginLandingEntry) window.location.replace("/");
    };
    window.addEventListener("popstate", goHome);
    return () => window.removeEventListener("popstate", goHome);
  }, []);
  return null;
}
