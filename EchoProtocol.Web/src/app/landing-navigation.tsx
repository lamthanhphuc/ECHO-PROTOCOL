"use client";

import styles from "./landing.module.css";

const links = [
  ["#about", "Giới thiệu"],
  ["#game-modes", "Hướng dẫn chơi"],
  ["#story", "Cốt truyện"],
  ["#maps", "Môi trường"],
  ["#operators", "Nhân vật"],
  ["#gallery", "Trưng bày"],
];

export function LandingNavigation() {
  const items = links.map(([href, label]) => <a key={href} href={href}>{label}</a>);
  return <>
    <nav className={styles.nav} aria-label="Trang chủ">{items}</nav>
    <details className={styles.mobileNav}
      onKeyDown={event => {
        if (event.key !== "Escape" || !event.currentTarget.open) return;
        event.preventDefault();
        event.currentTarget.open = false;
        event.currentTarget.querySelector("summary")?.focus();
      }}
      onClick={event => {
        if (!(event.target instanceof HTMLAnchorElement)) return;
        event.currentTarget.open = false;
        const destination = document.getElementById(event.target.hash.slice(1));
        if (destination) {
          destination.tabIndex = -1;
          destination.focus({ preventScroll: true });
        }
      }}>
      <summary>Mục lục</summary>
      <nav aria-label="Mục lục trang chủ">{items}</nav>
    </details>
  </>;
}
