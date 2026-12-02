"use client";

import { useEffect } from "react";

export function LoginBackToHome() {
  useEffect(() => {
    const loginUrl = window.location.href;
    if (!window.history.state?.loginBackToHome) {
      const loginState = window.history.state;
      // Preserve Next's state so this synthetic entry does not navigate away from login.
      window.history.replaceState({ ...loginState, loginLandingEntry: true }, "", "/");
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
