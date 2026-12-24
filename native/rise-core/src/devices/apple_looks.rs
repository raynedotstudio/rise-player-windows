//! The pictures of Apple devices, which the shell brings. The first whose names fit is used.

/// A device's picture. `{shade}` in the path is the first of `shades` with a word the colour has, or
/// `other`; `{conn}` and `{link3g}` tell devices with a SIM apart.
#[derive(Debug)]
pub(super) struct Look {
    /// What the device is called, any of these. Those joined with `+` must all be there, and one after
    /// `=` is a whole word. None is for every other device.
    pub names: &'static [&'static str],
    pub path: &'static str,
    pub shades: &'static [(&'static [&'static str], &'static str)],
    pub other: &'static str,
}

pub(super) const IPHONES: &[Look] = &[
    Look {
        names: &["duo"],
        path: "iphone/Standard/iphone-duo-{shade}.png",
        shades: &[(&["black", "dark"], "9")],
        other: "2",
    },
    Look {
        names: &["iphone18,1", "iphone18,2", "17 pro"],
        path: "iphone/Pro/iphone-17-pro-{shade}.png",
        shades: &[
            (&["orange", "gold"], "8"),
            (&["blue", "dark", "black"], "9"),
        ],
        other: "2",
    },
    Look {
        names: &["iphone18,3", "iphone 17"],
        path: "iphone/Standard/iphone-17-2.png",
        shades: &[],
        other: "",
    },
    Look {
        names: &["iphone18,4", "iphone air"],
        path: "iphone/Air/iphone-air-{shade}.png",
        shades: &[
            (&["silver", "white"], "2"),
            (&["gold"], "3"),
            (&["blue"], "9"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone18,5", "17e"],
        path: "iphone/SE/iphone-17e-{shade}.png",
        shades: &[(&["silver", "white"], "2"), (&["pink"], "6")],
        other: "1",
    },
    Look {
        names: &["iphone17,5", "16e"],
        path: "iphone/SE/iphone-16-e-{shade}.png",
        shades: &[(&["silver", "white"], "2")],
        other: "1",
    },
    Look {
        names: &["iphone17,1", "iphone17,2", "16 pro"],
        path: "iphone/Pro/iphone-16-pro-{shade}.png",
        shades: &[
            (&["white", "silver"], "2"),
            (&["natural"], "4"),
            (&["desert", "gold"], "5"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone17,3", "iphone17,4", "iphone 16"],
        path: "iphone/Standard/iphone-16-{shade}.png",
        shades: &[
            (&["white", "silver"], "2"),
            (&["blue", "ultramarine"], "4"),
            (&["teal", "green"], "12"),
            (&["pink"], "18"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone16,1", "iphone16,2", "15 pro"],
        path: "iphone/Pro/iphone-15-pro-{shade}.png",
        shades: &[
            (&["white", "silver"], "2"),
            (&["blue"], "5"),
            (&["natural"], "9"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone15,4", "iphone15,5", "iphone 15"],
        path: "iphone/Standard/iphone-15-{shade}.png",
        shades: &[
            (&["blue"], "4"),
            (&["green"], "7"),
            (&["yellow"], "9"),
            (&["pink"], "18"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone15,2", "iphone15,3", "14 pro"],
        path: "iphone/Pro/iphone-14-pro-{shade}.png",
        shades: &[
            (&["silver", "white"], "2"),
            (&["gold"], "3"),
            (&["purple"], "17"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone14,7", "iphone14,8", "iphone 14"],
        path: "iphone/Standard/iphone-14-{shade}.png",
        shades: &[
            (&["silver", "white", "starlight"], "2"),
            (&["blue"], "6"),
            (&["yellow"], "9"),
            (&["purple"], "17"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone14,2", "iphone14,3", "13 pro"],
        path: "iphone/Pro/iphone-13-pro-{shade}.png",
        shades: &[
            (&["silver", "white"], "2"),
            (&["gold"], "3"),
            (&["blue"], "9"),
            (&["green"], "18"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone14,4", "13 mini"],
        path: "iphone/Mini/iphone-13-mini-{shade}.png",
        shades: &[
            (&["silver", "white", "starlight"], "2"),
            (&["blue"], "4"),
            (&["pink"], "6"),
            (&["red"], "9"),
            (&["green"], "18"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone14,5", "iphone 13"],
        path: "iphone/Standard/iphone-13-{shade}.png",
        shades: &[
            (&["silver", "white", "starlight"], "2"),
            (&["blue"], "4"),
            (&["pink"], "6"),
            (&["red"], "9"),
            (&["green"], "18"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone13,3", "iphone13,4", "12 pro"],
        path: "iphone/Pro/iphone-12-pro-{shade}.png",
        shades: &[
            (&["silver", "white"], "2"),
            (&["gold"], "3"),
            (&["blue"], "9"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone13,1", "12 mini"],
        path: "iphone/Mini/iphone-12-mini-{shade}.png",
        shades: &[
            (&["silver", "white"], "2"),
            (&["green"], "6"),
            (&["blue"], "9"),
            (&["red"], "11"),
            (&["purple"], "18"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone13,2", "iphone 12"],
        path: "iphone/Standard/iphone-12-{shade}.png",
        shades: &[
            (&["silver", "white"], "2"),
            (&["green"], "6"),
            (&["blue"], "9"),
            (&["red"], "11"),
            (&["purple"], "18"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone12,3", "iphone12,5", "11 pro"],
        path: "iphone/Pro/iphone-11-pro-{shade}.png",
        shades: &[
            (&["silver", "white"], "2"),
            (&["gold"], "4"),
            (&["green"], "12"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone12,1", "iphone 11"],
        path: "iphone/Standard/iphone-11-{shade}.png",
        shades: &[
            (&["white", "silver"], "2"),
            (&["yellow"], "6"),
            (&["green"], "7"),
            (&["purple"], "11"),
            (&["red"], "12"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone11,8", "xr"],
        path: "iphone/Standard/iphone-xr-{shade}.png",
        shades: &[
            (&["white", "silver"], "2"),
            (&["yellow"], "6"),
            (&["blue"], "7"),
            (&["coral", "orange"], "8"),
            (&["red"], "9"),
        ],
        other: "1",
    },
    Look {
        names: &["iphone11,2", "iphone11,4", "iphone11,6", "xs"],
        path: "iphone/Pro/iphone-xs-{shade}.png",
        shades: &[(&["silver", "white"], "2"), (&["gold"], "4")],
        other: "1",
    },
    Look {
        names: &["iphone10,3", "iphone10,6", "iphone x"],
        path: "iphone/Pro/iphone-x-{shade}.png",
        shades: &[(&["silver", "white"], "2")],
        other: "1",
    },
    Look {
        names: &["se"],
        path: "iphone/SE/iphone-se3-{shade}.png",
        shades: &[(&["silver", "white", "starlight"], "2"), (&["red"], "6")],
        other: "1",
    },
    Look {
        names: &[],
        path: "iphone/Standard/iphone.png",
        shades: &[],
        other: "",
    },
];

pub(super) const IPAD_PROS: &[Look] = &[
    Look {
        names: &["m5+11-inch", "m5+11 inch"],
        path: "ipad/Pro/ipad-pro-11-inch-m5-{shade}.png",
        shades: &[(&["silver", "white", "starlight"], "2")],
        other: "1",
    },
    Look {
        names: &["m5"],
        path: "ipad/Pro/ipad-pro-13-inch-m5-{shade}.png",
        shades: &[(&["silver", "white", "starlight"], "2")],
        other: "1",
    },
    Look {
        names: &["m4"],
        path: "ipad/Pro/ipad-pro-m4-{shade}.png",
        shades: &[(&["silver", "white", "starlight"], "2")],
        other: "1",
    },
    Look {
        names: &["10.5"],
        path: "ipad/Pro/ipad-pro-10point5-{conn}-{shade}.png",
        shades: &[(&["silver"], "2"), (&["gold"], "3"), (&["rose"], "4")],
        other: "1",
    },
    Look {
        names: &["9.7"],
        path: "ipad/Pro/ipad-pro-9point7-{conn}-{shade}.png",
        shades: &[
            (&["silver"], "dadcdb"),
            (&["gold"], "e1ccb7"),
            (&["rose"], "e4c1b9"),
        ],
        other: "b9b7ba",
    },
    Look {
        names: &[
            "=ipad6,7", "=ipad6,8", "=ipad7,1", "=ipad7,2", "12.9+1st", "12.9+2nd",
        ],
        path: "ipad/Pro/ipad-pro-{conn}-{shade}.png",
        shades: &[(&["silver"], "d7d9d8"), (&["gold"], "e1ccb5")],
        other: "b4b5b9",
    },
    Look {
        names: &[
            "11-inch",
            "11 inch",
            "=ipad8,1",
            "=ipad8,2",
            "=ipad8,3",
            "=ipad8,4",
            "=ipad8,9",
            "=ipad8,10",
            "=ipad13,4",
            "=ipad13,5",
            "=ipad13,6",
            "=ipad13,7",
            "=ipad14,3",
            "=ipad14,4",
        ],
        path: "ipad/Pro/ipad-pro-11-{shade}.png",
        shades: &[(&["silver", "white", "starlight"], "2")],
        other: "1",
    },
    Look {
        names: &[
            "12.9",
            "=ipad8,5",
            "=ipad8,6",
            "=ipad8,7",
            "=ipad8,8",
            "=ipad8,11",
            "=ipad8,12",
            "=ipad13,8",
            "=ipad13,9",
            "=ipad13,10",
            "=ipad13,11",
            "=ipad14,5",
            "=ipad14,6",
        ],
        path: "ipad/Pro/ipad-pro-12point9-{shade}.png",
        shades: &[(&["silver", "white", "starlight"], "2")],
        other: "1",
    },
    Look {
        names: &[],
        path: "ipad/Pro/ipad-pro-m4-{shade}.png",
        shades: &[(&["silver", "white", "starlight"], "2")],
        other: "1",
    },
];

pub(super) const IPAD_MINIS: &[Look] = &[
    Look {
        names: &["a17", "ipad16,1", "ipad16,2"],
        path: "ipad/Mini/ipad-mini-a17-{shade}.png",
        shades: &[
            (&["blue"], "4"),
            (&["purple"], "6"),
            (&["starlight", "silver"], "7"),
        ],
        other: "1",
    },
    Look {
        names: &["6th", "ipad14,1", "ipad14,2"],
        path: "ipad/Mini/ipad-mini6-{shade}.png",
        shades: &[
            (&["starlight", "silver"], "3"),
            (&["purple"], "6"),
            (&["pink"], "7"),
        ],
        other: "1",
    },
    Look {
        names: &["5th", "ipad11,1", "ipad11,2"],
        path: "ipad/Mini/ipad-mini5-{conn}-{shade}.png",
        shades: &[(&["silver"], "2"), (&["gold"], "3")],
        other: "1",
    },
    Look {
        names: &["mini 4", "ipad5,1", "ipad5,2"],
        path: "ipad/Mini/ipad-mini4-{conn}-{shade}.png",
        shades: &[(&["silver"], "d7d9d8"), (&["gold"], "e1ccb5")],
        other: "b4b5b9",
    },
    Look {
        names: &["mini 3", "ipad4,7", "ipad4,8", "ipad4,9"],
        path: "ipad/Mini/ipad-mini3-{conn}-{shade}.png",
        shades: &[(&["silver"], "d7d9d8"), (&["gold"], "e1ccb5")],
        other: "b4b5b9",
    },
    Look {
        names: &["mini 2", "ipad4,4", "ipad4,5", "ipad4,6"],
        path: "ipad/Mini/ipad-mini2-{shade}.png",
        shades: &[(&["silver"], "d7d9d8")],
        other: "99989b",
    },
    Look {
        names: &["1st", "ipad2,5", "ipad2,6", "ipad2,7"],
        path: "ipad/Mini/ipad-mini-{shade}-{link3g}.png",
        shades: &[(&["silver", "white", "starlight"], "white")],
        other: "black",
    },
    Look {
        names: &[],
        path: "ipad/Mini/ipad-mini6-1.png",
        shades: &[],
        other: "",
    },
];

pub(super) const IPAD_AIRS: &[Look] = &[
    Look {
        names: &["m4+13-inch"],
        path: "ipad/Air/ipad-air-13-inch-m4-{shade}.png",
        shades: &[
            (&["blue"], "4"),
            (&["purple"], "6"),
            (&["starlight", "silver"], "7"),
        ],
        other: "1",
    },
    Look {
        names: &["m4"],
        path: "ipad/Air/ipad-air-11-inch-m4-{shade}.png",
        shades: &[
            (&["blue"], "4"),
            (&["purple"], "6"),
            (&["starlight", "silver"], "7"),
        ],
        other: "1",
    },
    Look {
        names: &["m3"],
        path: "ipad/Air/ipad-air-m3-{shade}.png",
        shades: &[
            (&["blue"], "4"),
            (&["purple"], "6"),
            (&["starlight", "silver"], "7"),
        ],
        other: "1",
    },
    Look {
        names: &["m2"],
        path: "ipad/Air/ipad-air-m2-{shade}.png",
        shades: &[
            (&["blue"], "4"),
            (&["purple"], "6"),
            (&["starlight", "silver"], "7"),
        ],
        other: "1",
    },
    Look {
        names: &["5th", "ipad13,16", "ipad13,17"],
        path: "ipad/Air/ipad-air5-{shade}.png",
        shades: &[
            (&["starlight", "silver"], "3"),
            (&["pink"], "4"),
            (&["purple"], "6"),
            (&["blue"], "7"),
        ],
        other: "1",
    },
    Look {
        names: &["4th", "ipad13,1", "ipad13,2"],
        path: "ipad/Air/ipad-air4-{shade}.png",
        shades: &[
            (&["silver"], "2"),
            (&["rose"], "3"),
            (&["green"], "4"),
            (&["blue"], "5"),
        ],
        other: "1",
    },
    Look {
        names: &["3rd", "ipad11,3", "ipad11,4"],
        path: "ipad/Air/ipad-air3-{conn}-{shade}.png",
        shades: &[(&["silver"], "2"), (&["gold"], "3")],
        other: "1",
    },
    Look {
        names: &["air 2", "ipad5,3", "ipad5,4"],
        path: "ipad/Air/ipad-air2-{conn}-{shade}.png",
        shades: &[(&["silver"], "d7d9d8"), (&["gold"], "e1ccb5")],
        other: "b4b5b9",
    },
    Look {
        names: &["1st", "ipad4,1", "ipad4,2", "ipad4,3"],
        path: "ipad/Air/ipad-air-{shade}.png",
        shades: &[(&["silver"], "d7d9d8")],
        other: "99989b",
    },
    Look {
        names: &[],
        path: "ipad/Air/ipad-air5-1.png",
        shades: &[],
        other: "",
    },
];

pub(super) const IPADS: &[Look] = &[
    Look {
        names: &["a16", "ipad15,7", "ipad15,8"],
        path: "ipad/Standard/ipad-a16-{shade}.png",
        shades: &[(&["blue"], "2"), (&["pink"], "3"), (&["yellow"], "4")],
        other: "1",
    },
    Look {
        names: &["10th", "ipad13,18", "ipad13,19"],
        path: "ipad/Standard/ipad-10-{shade}.png",
        shades: &[(&["blue"], "2"), (&["pink"], "3"), (&["yellow"], "4")],
        other: "1",
    },
    Look {
        names: &["9th", "ipad12,1", "ipad12,2"],
        path: "ipad/Standard/ipad-9-{conn}-{shade}.png",
        shades: &[(&["silver"], "2")],
        other: "1",
    },
    Look {
        names: &["8th", "ipad11,6", "ipad11,7"],
        path: "ipad/Standard/ipad-8-{conn}-{shade}.png",
        shades: &[(&["silver"], "2"), (&["gold"], "3")],
        other: "1",
    },
    Look {
        names: &["7th", "ipad7,11", "ipad7,12"],
        path: "ipad/Standard/ipad-7-{conn}-{shade}.png",
        shades: &[(&["silver"], "2"), (&["gold"], "3")],
        other: "1",
    },
    Look {
        names: &["6th", "ipad7,5", "ipad7,6"],
        path: "ipad/Standard/ipad-6-{conn}-{shade}.png",
        shades: &[(&["silver"], "2"), (&["gold"], "3")],
        other: "1",
    },
    Look {
        names: &["ipad 2", "ipad2,1", "ipad2,2", "ipad2,3", "ipad2,4"],
        path: "ipad/Standard/ipad-2-{shade}.png",
        shades: &[(&["silver", "white", "starlight"], "white")],
        other: "black",
    },
    Look {
        names: &[],
        path: "ipad/Standard/ipad.png",
        shades: &[],
        other: "",
    },
];
