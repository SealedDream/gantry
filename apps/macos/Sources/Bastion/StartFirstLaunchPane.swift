import AppKit
import SwiftUI
import BastionCore

/// 1.1 first launch: name the library file, pick where it lives and how it is protected, or open
/// one made earlier. Laid out like the New document form (StartCreatePane).
struct StartFirstLaunchPane: View {
    @Bindable var gate: DocumentGate
    @State private var name = LibraryFile.defaultName
    @State private var folder = LibraryFile.defaultFolder
    @State private var usePassword = false
    @State private var password = ""
    @State private var confirm = ""
    @State private var problem: String?
    @FocusState private var nameFocused: Bool

    private var mismatch: Bool { usePassword && !confirm.isEmpty && confirm != password }
    private var canCreate: Bool {
        !name.trimmingCharacters(in: .whitespaces).isEmpty && (!usePassword || (password.count >= 8 && password == confirm))
    }

    var body: some View {
        ViewThatFits(in: .vertical) {
            VStack(alignment: .leading, spacing: DS.Space.l) { fields; bottom }
                .frame(maxWidth: StartWindow.rightContent)
                .padding(DS.Space.xl)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            VStack(spacing: 0) {
                ScrollView(.vertical) {
                    fields.frame(maxWidth: StartWindow.rightContent)
                        .padding(.horizontal, DS.Space.xl).padding(.top, DS.Space.xl).padding(.bottom, DS.Space.m)
                        .frame(maxWidth: .infinity)
                }
                .scrollBounceBehavior(.basedOnSize)
                bottom.frame(maxWidth: StartWindow.rightContent)
                    .padding(.horizontal, DS.Space.xl).padding(.top, DS.Space.s).padding(.bottom, DS.Space.l)
                    .frame(maxWidth: .infinity)
            }
        }
        .onAppear { nameFocused = true }
        .onChange(of: gate.firstLaunchUsePasswordRequest) { _, want in if let want { usePassword = want } }
        .onChange(of: gate.firstLaunchCreateRequest) { _, _ in create() }
        .accessibilityIdentifier("start-first-launch")
    }

    private var fields: some View {
        VStack(alignment: .leading, spacing: DS.Space.m) {
            StartTitle(title: "Welcome to Gantry", detail: "Your connections are kept in one encrypted file.")
            VStack(alignment: .leading, spacing: DS.Space.s) {
                field("Name") {
                    TextField("Name", text: $name).textFieldStyle(.roundedBorder)
                        .focused($nameFocused).onSubmit(create)
                        .accessibilityIdentifier("first-launch-name")
                        .startFit(.field, "Name (first launch)")
                }
                field("Location") {
                    HStack(spacing: DS.Space.xs) {
                        Text(StartText.shortPath(folder.path)).lineLimit(1).truncationMode(.middle)
                            .frame(maxWidth: .infinity, alignment: .leading).help(folder.path)
                        Button("Choose…", action: chooseFolder)
                            .accessibilityIdentifier("first-launch-folder").startFit(.button, "Choose… (first launch)")
                    }
                }
                field("Protect") {
                    Picker("Protect", selection: $usePassword) {
                        Text("With my Mac login").tag(false)
                        Text("With a password").tag(true)
                    }
                    .pickerStyle(.radioGroup).labelsHidden()
                    .accessibilityIdentifier("first-launch-protection")
                }
                if usePassword {
                    field("Password") {
                        SecureField("8+ characters", text: $password).textFieldStyle(.roundedBorder)
                            .accessibilityIdentifier("first-launch-password").startFit(.field, "Password (first launch)")
                    }
                    field("Confirm") {
                        VStack(alignment: .leading, spacing: DS.Space.xxs) {
                            SecureField("Confirm password", text: $confirm).textFieldStyle(.roundedBorder)
                                .onSubmit(create)
                                .accessibilityIdentifier("first-launch-confirm").startFit(.field, "Confirm (first launch)")
                            StartProblem(text: mismatch ? "Passwords do not match." : nil)
                        }
                    }
                }
                Text(usePassword ? "Asked each time Gantry opens. A lost password cannot be recovered."
                                 : "Opens with your Mac login (Keychain), no prompt.")
                    .font(DS.Font.caption).foregroundStyle(.secondary)
                    .padding(.leading, StartCreatePane.labelWidth + DS.Space.xs)
                StartProblem(text: problem)
            }
        }
    }

    private var bottom: some View {
        VStack(alignment: .leading, spacing: DS.Space.l) {
            HStack(spacing: DS.Space.xs) {
                Button("Open Existing File…", action: openExisting)
                    .accessibilityIdentifier("first-launch-open").startFit(.button, "Open Existing File…", pinned: true)
                Spacer(minLength: 0)
                Button("Create", action: create)
                    .buttonStyle(.borderedProminent).keyboardShortcut(.defaultAction)
                    .disabled(!canCreate)
                    .accessibilityIdentifier("first-launch-create").startFit(.button, "Create (first launch)", pinned: true)
            }
            .controlSize(.large)
            StartFooter()
        }
    }

    private func field<C: View>(_ label: String, @ViewBuilder _ content: () -> C) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: DS.Space.xs) {
            Text(label).foregroundStyle(.secondary).frame(width: StartCreatePane.labelWidth, alignment: .trailing)
                .accessibilityHidden(true)
            content()
        }
    }

    private func create() {
        guard canCreate, let model = gate.model else { return }
        problem = model.createFirstLibrary(name: name, folder: folder, password: usePassword ? password : nil)
        if problem == nil { password = ""; confirm = ""; gate.openPersonal() }
    }

    private func openExisting() {
        gate.openFirstLaunchFile()
        problem = gate.problem
    }

    private func chooseFolder() {
        if let url = DocumentDialogs.chooseFolder(title: "Choose Folder", start: folder) { folder = url }
    }
}
