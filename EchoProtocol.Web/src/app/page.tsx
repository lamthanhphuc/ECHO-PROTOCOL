import type { Metadata } from "next";
import Image from "next/image";
import Link from "next/link";
import { LandingGallery } from "./landing-gallery";
import { MentorSurprise } from "./mentor-surprise";
import { LandingNavigation } from "./landing-navigation";
import { LandingMaps } from "./landing-maps";
import { LandingOperators } from "./landing-operators";
import styles from "./landing.module.css";

const description = "ECHO PROTOCOL là game kinh dị sinh tồn. Cùng đồng đội hoàn thành nhiệm vụ và tìm đường thoát.";

export const metadata: Metadata = {
  title: { absolute: "ECHO PROTOCOL — Kinh dị sinh tồn" },
  description,
  openGraph: {
    title: "ECHO PROTOCOL",
    description,
    type: "website",
    locale: "vi_VN",
    ...(process.env.WEB_PUBLIC_ORIGIN && {
      images: [{
        url: new URL("/media/facility.webp", process.env.WEB_PUBLIC_ORIGIN).href,
        alt: "Hành lang trong artwork ECHO PROTOCOL",
      }],
    }),
  },
};

const aboutFeatures = [
  {
    title: "Một mình hoặc cùng đồng đội",
    description: "Tiến vào vùng phong tỏa một mình hoặc lập đội tối đa 4 người. Khi có đồng đội, hãy chia nhau tìm vật phẩm, phối hợp hoàn thành nhiệm vụ và ứng cứu nhau khi nguy hiểm ập đến.",
  },
  {
    title: "Luôn có thứ đang săn đuổi",
    description: "Quái vật có thể phát hiện, lần theo và tấn công khi bạn mất cảnh giác. Cắt đuôi được chúng chỉ cho bạn thêm thời gian để tìm chỗ ẩn hoặc đổi đường.",
  },
  {
    title: "Sống sót, nhận thưởng, chuẩn bị",
    description: "Tích lũy kinh nghiệm và tín dụng từ những trận đủ điều kiện nhận thưởng. Xem thành tích trong hồ sơ và dùng tín dụng để mở khóa vật phẩm, nhân vật, trang phục hoặc bạn đồng hành trong cửa hàng.",
  },
];

export default function Home() {
  return (
    <main className={styles.landing}>
      <a className={styles.skip} href="#intro">Đến nội dung</a>
      <header className={styles.header}>
        <div className={styles.bar}>
          <Link className={styles.brand} href="/" aria-label="ECHO PROTOCOL, trang chủ"><Image src="/echo-login-logo.png?v=3" alt="" width={159} height={160} /></Link>
          <LandingNavigation />
          <Link className={styles.portal} href="/login">Đăng nhập</Link>
        </div>
      </header>

      <section id="intro" tabIndex={-1} className={styles.hero} aria-labelledby="game-title">
        <Image className={styles.heroImage} src="/media/facility.webp" alt="" fill priority sizes="100vw" />
        <div className={styles.heroContent}>
          <h1 id="game-title" className={styles.heroLogo}>
            <Image
              src="/echo-title.png?v=2"
              alt="ECHO PROTOCOL"
              width={2048}
              height={754}
              sizes="(max-width: 640px) 92vw, 900px"
              priority
            />
          </h1>
          <p className={styles.heroLead}>Game kinh dị sinh tồn hợp tác dành cho 1–4 người chơi.</p>
          <div className={styles.heroActions}>
            <a className={styles.cta} href="#game-modes">Khám phá chế độ chơi <span aria-hidden="true">↓</span></a>
            <a className={styles.trailerLink} href="#trailer">Xem trailer</a>
          </div>
          <MentorSurprise />
        </div>
      </section>

      <section id="about" className={styles.aboutSection} aria-labelledby="about-title">
        <div className={styles.section}>
          <div className={styles.aboutHead}>
            <div className={styles.signalDivider} aria-hidden="true"><span /></div>
            <h2 id="about-title">GIAO THỨC KỲ LẠ LIỆU BẠN CÓ LẮNG NGHE?</h2>
          </div>
          <div className={styles.aboutGrid}>
            {aboutFeatures.map(({ title, description }) => (
              <article key={title}>
                <span className={styles.signalMark} aria-hidden="true" />
                <div><h3>{title}</h3><p>{description}</p></div>
              </article>
            ))}
          </div>
        </div>
      </section>

      <section id="game-modes" tabIndex={-1} className={styles.section} aria-labelledby="modes-title">
        <div className={styles.sectionHead}><h2 id="modes-title">Hướng dẫn chơi</h2></div>
        <div className={styles.modeGrid}>
          <article><h3>Khám phá</h3><p>Khôi phục hệ thống, hoàn thành mục tiêu và mở đường sơ tán.</p></article>
          <article><h3>Thanh trừng</h3><p>Phối hợp với đồng đội để săn và tiêu diệt các sinh vật bất thường.</p></article>
          <article><h3>Thu hồi</h3><p>Tìm và đưa phế liệu về điểm tập kết để hoàn thành chỉ tiêu mỗi ngày.</p></article>
        </div>
      </section>

      <section id="story" className={styles.section} aria-labelledby="story-title">
        <div className={styles.storyPanel}>
          <div className={styles.storyImage}>
            <Image src="/media/research-1.webp" alt="" fill sizes="(max-width: 760px) 95vw, 65vw" />
          </div>
          <div className={styles.storyContent}>
            <h2 id="story-title">NHỮNG KHU VỰC BỊ LÃNG QUÊN</h2>
            <p>Sau một loạt sự cố bất thường, nhiều khu vực bị phong tỏa và mất liên lạc với thế giới bên ngoài. Nguồn điện lần lượt tắt, các tuyến sơ tán bị cắt đứt. Thế nhưng từ bên kia ranh giới phong tỏa, những tín hiệu cảnh báo vẫn tiếp tục truyền về.</p>
            <p>Các báo cáo cuối cùng chỉ ghi nhận những cuộc chạm trán với sinh vật chưa xác định. Sau đó, tín hiệu liên lạc đột ngột biến mất.</p>
            <p>Giao thức ECHO được kích hoạt. Tùy tình hình tại hiện trường, các đội phản ứng được điều động để khôi phục hệ thống và mở đường sơ tán, hoặc thanh trừng những sinh vật đang đe dọa khu vực.</p>
            <p>Càng tiến sâu, họ càng khó giữ được đường quay về. Sau những cánh cửa đã khóa và dọc các tuyến sơ tán bị bỏ lại, có thứ vẫn di chuyển.</p>
            <p className={styles.storyQuestion}>Điều gì đã thực sự xảy ra bên trong vùng phong tỏa?</p>
            <a className={styles.secondary} href="#maps">Khám phá các khu vực <span aria-hidden="true">↓</span></a>
          </div>
        </div>
      </section>

      <LandingMaps />

      <section id="operators" className={styles.section} aria-labelledby="operators-title">
        <div className={styles.sectionHead}><h2 id="operators-title">Nhân vật có thể chọn</h2></div>
        <LandingOperators />
      </section>

      <LandingGallery />

    </main>
  );
}
