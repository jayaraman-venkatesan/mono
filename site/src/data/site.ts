export type Link = {
  label: string;
  href: string;
};

export const site = {
  name: "Jayaraman Venkatesan",
  title: "Jayaraman Venkatesan",
  description:
    "Jayaraman Venkatesan is a backend engineer in Detroit who works on databases, data pipelines and AI engineering.",
  headline: "AI made engineering fun again.",
  introduction: "I'm a backend engineer in Detroit. I like databases, data pipelines and AI engineering.",
  resumeLine: "SDE III at United Wholesale Mortgage. MS Computer Science, Northeastern.",
  location: "Detroit, Michigan",
  resume: "/resume.pdf",
  email: "jayvenkat1998@gmail.com",
  source: "https://github.com/jayaraman-venkatesan/jayaraman-venkatesan.github.io",
  github: "https://github.com/jayaraman-venkatesan",
  linkedin: "https://www.linkedin.com/in/jayaraman-venkatesan/",
  nav: [
    { label: "Projects", href: "/#map" },
    { label: "Isolation demo", href: "/#isolation" },
    { label: "Experience", href: "/#experience" },
    { label: "Case studies", href: "/work/" },
    { label: "Writing", href: "/writing/" },
    { label: "Résumé", href: "/resume.pdf" },
  ] satisfies Link[],
};
