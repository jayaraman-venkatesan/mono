export type Education = {
  school: string;
  degree: string;
  location: string;
  start: string;
  end: string;
  distinction: string;
};

export const education: Education[] = [
  {
    school: "Northeastern University, Khoury College of Computer Sciences",
    degree: "Master of Science in Computer Science",
    location: "Boston, Massachusetts",
    start: "August 2022",
    end: "April 2024",
    distinction: "GPA 4.00",
  },
  {
    school: "Madras Institute of Technology",
    degree: "Bachelor of Engineering in Computer Science",
    location: "Chennai, Tamil Nadu",
    start: "August 2016",
    end: "August 2020",
    distinction: "GPA 8.33/10",
  },
];
