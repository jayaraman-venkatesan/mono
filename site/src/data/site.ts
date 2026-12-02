export type NavItem = {
  label: string;
  href: string;
};

export type SocialLink = {
  label: string;
  href: string;
};

export type SiteConfig = {
  name: string;
  title: string;
  description: string;
  eyebrow: string;
  headline: string;
  introduction: string;
  location: string;
  portrait: string;
  resume: string;
  email: string;
  nav: NavItem[];
  social: SocialLink[];
};

export const site: SiteConfig = {
  name: "Jayaraman Venkatesan",
  title: "Jayaraman Venkatesan — Software Engineer",
  description:
    "Software engineer building dependable platforms, distributed services, and thoughtful product experiences.",
  eyebrow: "Systems + Product",
  headline: "I engineer complex systems into clear outcomes.",
  introduction:
    "I build dependable platforms, distributed services, and thoughtful product experiences—from enterprise payments and identity to research tools with social impact.",
  location: "Detroit, Michigan",
  portrait: "/images/my-pic.jpeg",
  resume: "/resume.pdf",
  email: "jayvenkat1998@gmail.com",
  nav: [
    { label: "Work", href: "/#work" },
    { label: "Experience", href: "/#experience" },
    { label: "Open Source", href: "/#open-source" },
    { label: "Writing", href: "/#writing" },
    { label: "About", href: "/#about" },
    { label: "Contact", href: "/#contact" },
  ],
  social: [
    {
      label: "LinkedIn",
      href: "https://www.linkedin.com/in/jayaraman-venkatesan/",
    },
    {
      label: "GitHub",
      href: "https://github.com/jayaraman-venkatesan",
    },
  ],
};
